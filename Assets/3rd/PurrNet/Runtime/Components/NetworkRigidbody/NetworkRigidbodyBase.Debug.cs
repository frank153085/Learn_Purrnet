using UnityEngine;

namespace PurrNet
{
    public abstract partial class NetworkRigidbodyBase
    {
        [Header("Debug")]
        [SerializeField] private bool _debugGizmos;
#if UNITY_EDITOR
        [SerializeField] private float _debugTextOffset = 2f;
#endif

        private void OnDrawGizmos()
        {
            if (_debugGizmos && hasBody)
                RigidbodyDebugView.DrawPose(this);
        }

        private void OnDrawGizmosSelected()
        {
            if (hasBody && isSpawned && !isController)
                RigidbodyDebugView.DrawPrediction(this);
        }

#if UNITY_EDITOR
        private void OnEnable()
        {
            PurrOnGUI.Subscribe(DrawDebugGUI);
        }

        private void OnDisable()
        {
            PurrOnGUI.Unsubscribe(DrawDebugGUI);
        }

        private void DrawDebugGUI()
        {
            if (_debugGizmos && isSpawned && hasBody)
                RigidbodyDebugView.DrawOverlay(this);
        }
#endif

        private static class RigidbodyDebugView
        {
            public static void DrawPose(NetworkRigidbodyBase body)
            {
                bool amIController = body.isSpawned && body.isController;
                var current = body.bodyPosition;
                Gizmos.color = amIController ? Color.green : Color.cyan;
                Gizmos.DrawWireSphere(current, 0.2f);

                if (!amIController && body.isSpawned)
                {
                    if (!body.TryToWorldPosition(body._target.position, body._target.parent, body._target.positionFrame, out var worldTargetPos))
                        return;
                    Quaternion worldTargetRot = body.ToWorldRotation(body._target.rotation, body._target.parent);

                    Gizmos.color = new Color(1f, 1f, 1f, 0.3f);
                    if (body.TryToWorldPosition(body._playback.diagnostics.rawPosition, body._playback.diagnostics.rawParent,
                            body._playback.diagnostics.rawFrame, out var rawPosition))
                        Gizmos.DrawWireSphere(rawPosition, 0.1f);

                    Gizmos.color = Color.red;
                    Gizmos.DrawLine(current, worldTargetPos);

                    Gizmos.color = new Color(1f, 0.5f, 0f);
                    Gizmos.matrix = Matrix4x4.TRS(worldTargetPos, NormalizeQuaternion(worldTargetRot), Vector3.one * 0.3f);
                    Gizmos.DrawWireCube(Vector3.zero, Vector3.one);
                    Gizmos.matrix = Matrix4x4.identity;
                }

                Gizmos.color = Color.blue;
                Gizmos.DrawRay(current, body.bodyLinearVelocity * 0.5f);
            }

            public static void DrawPrediction(NetworkRigidbodyBase body)
            {
                if (!body.TryToWorldPosition(body._playback.diagnostics.prePredictionTarget, body._target.parent, body._target.positionFrame,
                        out var worldPrePred) ||
                    !body.TryToWorldPosition(body._target.position, body._target.parent, body._target.positionFrame, out var worldTargetPos))
                    return;

                Gizmos.color = Color.yellow;
                Gizmos.DrawWireSphere(worldPrePred, 0.15f);

                Gizmos.color = Color.magenta;
                Gizmos.DrawWireSphere(worldTargetPos, 0.15f);

                if (body._smoothing.predictionFactor > 0f)
                {
                    Gizmos.color = Color.magenta;
                    Gizmos.DrawLine(worldPrePred, worldTargetPos);
                }
            }

#if UNITY_EDITOR
            public static void DrawOverlay(NetworkRigidbodyBase body)
            {
                Camera cam = Camera.main;
                if (cam == null)
                    return;

                Vector3 worldPos = body.bodyPosition + Vector3.up * body._debugTextOffset;
                Vector3 screenPos = cam.WorldToScreenPoint(worldPos);

                if (screenPos.z < 0)
                    return;

                screenPos.y = Screen.height - screenPos.y;

                DrawLabel(screenPos, FormatStatus(body));
            }

            private static string FormatStatus(NetworkRigidbodyBase body)
            {
                bool amIController = body.isController;
                bool targetAvailable = body.TryToWorldPosition(body._target.position, body._target.parent, body._target.positionFrame, out var worldTargetPos);
                float posError = targetAvailable ? body.GetPositionError(worldTargetPos) : 0f;
                float rotError = targetAvailable ? Quaternion.Angle(body.bodyRotation, NormalizeQuaternion(body.ToWorldRotation(body._target.rotation, body._target.parent))) : 0f;
                float velocityMagnitude = body.bodyLinearVelocity.magnitude;

                double bufferSpan = body._playback.span;

                float ratio = 0f;
                if (!amIController)
                {
                    float range = Mathf.Max(body._spring.correctionRange, 0.01f);
                    ratio = Mathf.Clamp01(posError / range);
                }

                string frame = DescribeFrame(body);
                return $"<b>{body.GetType().Name}</b>\n" +
                       $"Server: {body.isServer} | Controller: {amIController}\n" +
                       $"OwnerAuth: {body._authority.ownerAuth}\n" +
                       $"Owner: {(body.owner.HasValue ? body.owner.Value.ToString() : "none")}\n" +
                       $"Frame: {frame}\n" +
                       $"---\n" +
                       $"Pos Error: {(targetAvailable ? $"{posError:F3}m" : "Unavailable")}\n" +
                       $"Rot Error: {(targetAvailable ? $"{rotError:F1}deg" : "Unavailable")}\n" +
                       $"Ratio: {ratio:F3}\n" +
                       $"Velocity: {velocityMagnitude:F2}\n" +
                       $"Correcting: {(amIController ? "-" : body._correction.lastReason)}\n" +
                       $"---\n" +
                       $"Buffer: {body._playback.count}/{RigidbodySnapshotBuffer.Capacity}\n" +
                       $"Sample: {body._playback.diagnostics.FormatMode()}\n" +
                       $"Span: {bufferSpan:F3}s\n" +
                       $"Delay: {body.interpolationDelay:F3}s\n" +
                       $"Predict: {body._smoothing.predictionFactor:F2}\n" +
                       $"PredOffset: {body._playback.diagnostics.predictionOffset:F3}m";
            }

            private static string DescribeFrame(NetworkRigidbodyBase body)
            {
                var parent = body.GetSyncParentIdentity();
                if (body._parentBinding.soft && body._parentBinding.soft.isSpawned)
                    return $"Soft->{body._parentBinding.soft.name}";
                if (parent)
                    return $"Parent->{parent.name}";
                return body._authority.space == RigidbodyTransformSpace.Local ? "Local" : "World";
            }

            private static void DrawLabel(Vector3 screenPos, string info)
            {
                GUIStyle style = new GUIStyle(GUI.skin.label)
                {
                    fontSize = 12,
                    normal = { textColor = Color.white },
                    richText = true
                };

                Vector2 size = style.CalcSize(new GUIContent(info));
                Rect bgRect = new Rect(screenPos.x - size.x / 2 - 5, screenPos.y, size.x + 10, size.y + 10);

                GUI.color = new Color(0, 0, 0, 0.7f);
                GUI.DrawTexture(bgRect, Texture2D.whiteTexture);
                GUI.color = Color.white;

                GUI.Label(new Rect(screenPos.x - size.x / 2, screenPos.y + 5, size.x, size.y), info, style);
            }
#endif
        }
    }
}
