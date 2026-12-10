using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace LearnPurrnet.Arena.Editor
{
    [InitializeOnLoad]
    public static class ArenaRangeCheck
    {
        const string Active = "ArenaRangeCheckActive";
        static bool entered;
        static ArenaPlay play;
        static float begin;
        static int stage = -1;
        static bool rifleWall, rocketWall, flight, backwards, rifleFlash, explosion, react, grip;
        static float originalX;
        static int hitsBeforeRocket;
        static ArenaRangeCheck()
        {
            EditorApplication.update += Advance;
        }
        public static void Run()
        {
            EditorSceneManager.OpenScene("Assets/Arena/Scenes/ArenaLobby.unity");
            SessionState.SetBool(Active, true);
            SessionState.SetFloat("ArenaRangeDeadline", (float)EditorApplication.timeSinceStartup + 85);
            EditorApplication.EnterPlaymode();
        }
        static FighterInput Drive()
        {
            var p = play.fighters[0].State.position;
            var gun = stage == 2 || stage == 4 ? Gun.Launcher : Gun.Rifle;
            var dest = stage == 0   ? new Vector2(6, 2)
                       : stage >= 3 ? play.Frame.second.position + Vector2.up * 1.6f
                                    : new Vector2(0, .45f);
            return new FighterInput { gun = gun, move = stage == 0 ? -1 : 0, fire = stage != 0,
                                      aim = (dest - ArenaMap.Shoulder(p, gun)).normalized };
        }
        static void Advance()
        {
            if (!SessionState.GetBool(Active, false))
                return;
            try
            {
                if (EditorApplication.timeSinceStartup > SessionState.GetFloat("ArenaRangeDeadline", 0))
                    throw new Exception("Range timed out");
                if (!EditorApplication.isPlaying)
                    return;
                if (!entered || stage == 5)
                {
                    var lobby = Object.FindFirstObjectByType<ArenaLobby>();
                    if (!lobby) return;
                    if (stage == 5) { Debug.Log("RANGE PASS returned to lobby"); End(0); return; }
                    entered = true;
                    lobby.OpenOffline();
                    return;
                }
                if (!play)
                    play = Object.FindFirstObjectByType<ArenaPlay>();
                if (!play || !play.fighters[0])
                    return;
                if (stage < 0)
                {
                    stage = 0;
                    begin = Time.time;
                    originalX = play.fighters[0].transform.position.x;
                    play.inputOverride = Drive;
                }
                var v = play.fighters[0];
                float elapsed = Time.time - begin;
                if (stage == 0)
                    backwards |= v.State.position.x < originalX - .3f && v.State.moving &&
                                 Vector3.Dot(v.Barrel.forward, Vector3.right) > .9f;
                var fx = play.View.effects;
                foreach (Transform child in fx.transform)
                {
                    if (child.name.StartsWith("MuzzleFlash"))
                        rifleFlash = true;
                    var line = child.GetComponent<LineRenderer>();
                    if (stage == 1 && line && Mathf.Abs(line.GetPosition(1).x + .7f) < .06f)
                        rifleWall = true;
                    if (stage == 2 && child.name.StartsWith("RocketRound") && child.position.x < -1)
                        flight = true;
                    if (stage == 2 && child.name.StartsWith("RocketExplosion") &&
                        Mathf.Abs(child.position.x + .7f) < .2f)
                    {
                        rocketWall = true;
                        explosion = child.GetComponentsInChildren<ParticleSystem>().Length == 3;
                    }
                }
                if (stage == 2 && v.State.gun == Gun.Launcher)
                {
                    grip |= v.launcher.weapon.gameObject.activeSelf && !v.rifle.weapon.gameObject.activeSelf &&
                            Vector3.Distance(v.leftHand.position, v.launcher.leftGrip.position) < .08f &&
                            Vector3.Dot(v.Barrel.forward, v.State.aim) > .99f;
                }
                if (stage == 3)
                    react |= play.ConfirmedHits > 0 && play.Frame.second.health < play.map.rules.health &&
                             play.fighters[1].animator.GetCurrentAnimatorStateInfo(0).IsName("HitReact");
                if (stage == 3 && react)
                {
                    hitsBeforeRocket = play.ConfirmedHits;
                    stage = 4;
                    begin = Time.time;
                    return;
                }
                if (stage == 4 && play.ConfirmedHits > hitsBeforeRocket && v.State.gun == Gun.Launcher)
                {
                    if (!(rifleWall && rocketWall && flight && backwards && rifleFlash && explosion && grip))
                        throw new Exception(
                            $"range wall={rifleWall}/{rocketWall} flight={flight} backpedal={backwards} flash={rifleFlash} explosion={explosion} grip={grip}");
                    var rules = play.map.rules;
                    if (!rules.IsFinished(0, 2, 2, out int tie) || tie != -1 ||
                        !rules.IsFinished(0, 1, 2, out int win) || win != 1 || rules.IsFinished(1, 2, 2, out _))
                        throw new Exception("Timed match result is incorrect");
                    if (play.Frame.second.health > rules.health - rules.rifleDamage - 10)
                        throw new Exception("Direct rocket failed to damage the exposed target");
                    Capture(play.View.vista);
                    Debug.Log("RANGE PASS backpedal, muzzle axis, left-hand grip, wall tracer, rocket flight, " +
                              "three-part explosion, hit reaction and health");
                    stage = 5;
                    play.leave();
                    return;
                }
                if (stage < 3 && elapsed > (stage == 0 ? .42f : stage == 1 ? .48f : 1.6f))
                {
                    if (stage == 2 && play.Frame.second.health != play.map.rules.health)
                        throw new Exception("Wall did not shield target");
                    stage++;
                    begin = Time.time;
                }
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                End(1);
            }
        }
        static void Capture(Camera cam)
        {
            Directory.CreateDirectory("Builds/Arena");
            var rt = RenderTexture.GetTemporary(1280, 720, 24);
            cam.targetTexture = rt;
            float size = cam.orthographicSize;
            cam.orthographicSize = 5.18f;
            cam.Render();
            var prev = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(rt.width, rt.height, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
            tex.Apply();
            File.WriteAllBytes("Builds/Arena/WeaponRange.png", tex.EncodeToPNG());
            Object.DestroyImmediate(tex);
            RenderTexture.active = prev;
            cam.targetTexture = null;
            cam.orthographicSize = size;
            RenderTexture.ReleaseTemporary(rt);
        }
        static void End(int code)
        {
            SessionState.SetBool(Active, false);
            EditorApplication.Exit(code);
        }
    }
}
