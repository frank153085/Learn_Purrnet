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
            if (!_debugGizmos || !hasBody)
                return;

            bool amIController = isSpawned && IsController(_authority.ownerAuth);

            Gizmos.color = amIController ? Color.green : Color.cyan;
            Gizmos.DrawWireSphere(bodyPosition, 0.2f);

            if (!amIController && isSpawned)
            {
                if (!TryToWorldPosition(_target.position, _target.parent, _target.positionFrame, out var worldTargetPos))
                    return;
                Quaternion worldTargetRot = ToWorldRotation(_target.rotation, _target.parent);

                Gizmos.color = new Color(1f, 1f, 1f, 0.3f);
                if (TryToWorldPosition(_playback.diagnostics.rawPosition, _playback.diagnostics.rawParent,
                        _playback.diagnostics.rawFrame, out var rawPosition))
                    Gizmos.DrawWireSphere(rawPosition, 0.1f);

                Gizmos.color = Color.red;
                Gizmos.DrawLine(bodyPosition, worldTargetPos);

                Gizmos.color = new Color(1f, 0.5f, 0f);
                Gizmos.matrix = Matrix4x4.TRS(worldTargetPos, NormalizeQuaternion(worldTargetRot), Vector3.one * 0.3f);
                Gizmos.DrawWireCube(Vector3.zero, Vector3.one);
                Gizmos.matrix = Matrix4x4.identity;
            }

            Gizmos.color = Color.blue;
            Gizmos.DrawRay(bodyPosition, GetLinearVelocity() * 0.5f);
        }

        private void OnDrawGizmosSelected()
        {
            if (!hasBody || !isSpawned || IsController(_authority.ownerAuth))
                return;

            if (!TryToWorldPosition(_playback.diagnostics.prePredictionTarget, _target.parent, _target.positionFrame,
                    out var worldPrePred) ||
                !TryToWorldPosition(_target.position, _target.parent, _target.positionFrame, out var worldTargetPos))
                return;

            Gizmos.color = Color.yellow;
            Gizmos.DrawWireSphere(worldPrePred, 0.15f);

            Gizmos.color = Color.magenta;
            Gizmos.DrawWireSphere(worldTargetPos, 0.15f);

            if (_smoothing.predictionFactor > 0f)
            {
                Gizmos.color = Color.magenta;
                Gizmos.DrawLine(worldPrePred, worldTargetPos);
            }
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
            if (!_debugGizmos || !isSpawned || !hasBody)
                return;

            Camera cam = Camera.main;
            if (cam == null)
                return;

            Vector3 worldPos = bodyPosition + Vector3.up * _debugTextOffset;
            Vector3 screenPos = cam.WorldToScreenPoint(worldPos);

            if (screenPos.z < 0)
                return;

            screenPos.y = Screen.height - screenPos.y;

            bool amIController = IsController(_authority.ownerAuth);
            bool targetAvailable = TryToWorldPosition(_target.position, _target.parent, _target.positionFrame, out var worldTargetPos);
            float posError = targetAvailable ? GetPositionError(worldTargetPos) : 0f;
            float rotError = targetAvailable ? Quaternion.Angle(bodyRotation, NormalizeQuaternion(ToWorldRotation(_target.rotation, _target.parent))) : 0f;
            float velocityMagnitude = GetLinearVelocity().magnitude;

            double bufferSpan = _playback.span;

            float ratio = 0f;
            if (!amIController)
            {
                float range = Mathf.Max(_spring.correctionRange, 0.01f);
                ratio = Mathf.Clamp01(posError / range);
            }

            var syncParentInstance = GetSyncParentIdentity();
            string frame = _parentBinding.soft && _parentBinding.soft.isSpawned
                ? $"Soft->{_parentBinding.soft.name}"
                : syncParentInstance ? $"Parent->{syncParentInstance.name}"
                : _authority.space == RigidbodyTransformSpace.Local ? "Local" : "World";

            string info = $"<b>{GetType().Name}</b>\n" +
                          $"Server: {isServer} | Controller: {amIController}\n" +
                          $"OwnerAuth: {_authority.ownerAuth}\n" +
                          $"Owner: {(owner.HasValue ? owner.Value.ToString() : "none")}\n" +
                          $"Frame: {frame}\n" +
                          $"---\n" +
                          $"Pos Error: {(targetAvailable ? $"{posError:F3}m" : "Unavailable")}\n" +
                          $"Rot Error: {(targetAvailable ? $"{rotError:F1}deg" : "Unavailable")}\n" +
                          $"Ratio: {ratio:F3}\n" +
                          $"Velocity: {velocityMagnitude:F2}\n" +
                          $"Correcting: {(amIController ? "-" : _correction.lastReason)}\n" +
                          $"---\n" +
                          $"Buffer: {_playback.count}/{RigidbodySnapshotBuffer.Capacity}\n" +
                          $"Sample: {_playback.diagnostics.FormatMode()}\n" +
                          $"Span: {bufferSpan:F3}s\n" +
                          $"Delay: {interpolationDelay:F3}s\n" +
                          $"Predict: {_smoothing.predictionFactor:F2}\n" +
                          $"PredOffset: {_playback.diagnostics.predictionOffset:F3}m";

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
