using System;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LearnPurrnet.Arena.Editor
{
    internal static class ArenaBlastCheck
    {
        internal static void Run(ArenaRules rules, bool coverTarget)
        {
            var scene = SceneManager.CreateScene("Blast verification " + coverTarget,
                                                 new CreateSceneParameters(LocalPhysicsMode.Physics3D));
            var root = new GameObject("Range fixture");
            SceneManager.MoveGameObjectToScene(root, scene);
            var map = root.AddComponent<ArenaMap>();
            map.rules = rules;
            Transform Spawn(string name, float x)
            {
                var p = new GameObject(name).transform;
                p.SetParent(root.transform, false);
                p.localPosition = Vector3.right * x;
                return p;
            }
            map.spawns = new[] { Spawn("Shooter", -3.8f), Spawn("Target", 1f) };
            map.cover = Array.Empty<BoxCollider>();
            if (coverTarget)
            {
                var wall = new GameObject("Wall");
                wall.transform.SetParent(root.transform, false);
                wall.layer = ArenaMap.WorldLayer;
                var collider = wall.AddComponent<BoxCollider>();
                collider.size = new Vector3(.4f, 3, 1.6f);
                collider.center = Vector3.up * 1.5f;
                map.cover = new[] { collider };
            }
            using (var battle = new ArenaBattle(map, false))
            {
                int explosions = 0, damageEvents = 0;
                battle.OnCue += cue =>
                {
                    if (cue.kind == Cue.Explosion && cue.contact)
                        explosions++;
                    if (cue.kind == Cue.Hit)
                        damageEvents++;
                };
                var input = new FighterInput { gun = Gun.Launcher, aim = Vector2.right };
                var other = new FighterInput { aim = Vector2.left };
                for (int i = 0; i < 90; i++)
                {
                    input.fire = i == 37;
                    input.sequence = i + 1;
                    battle.Step(input, other, i);
                }
                int health = battle.Get(1).health;
                if (explosions != 1 || battle.Get(0).ammo != rules.rocketsPerLife - 1 ||
                    battle.ActiveMissiles != 0 ||
                    (coverTarget ? health != rules.health || damageEvents != 0
                                 : health >= rules.health || damageEvents != 1))
                    throw new Exception(
                        $"Blast check failed: covered={coverTarget}, explosions={explosions}, damage={damageEvents}, health={health}");
            }
            SceneManager.UnloadSceneAsync(scene);
        }
    }
}
