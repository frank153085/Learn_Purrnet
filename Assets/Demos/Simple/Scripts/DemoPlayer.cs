using PurrNet;
using UnityEngine;

namespace LearnPurrnet
{
    [RequireComponent(typeof(NetworkTransform))]
    public sealed class DemoPlayer : MonoBehaviour
    {
        [SerializeField] private float speed = 4f;
        [SerializeField] private Vector2 movementLimits = new Vector2(6.5f, 3.5f);
        [SerializeField] private Animator animator;

        public static DemoPlayer Local { get; private set; }

        private NetworkTransform networkTransform;
        private static readonly int Moving = Animator.StringToHash("Moving");
        private Vector3 lastPosition;
        private float movingUntil;

        private void Awake()
        {
            networkTransform = GetComponent<NetworkTransform>();
        }

        private void OnEnable()
        {
            lastPosition = transform.position;
            movingUntil = 0f;
        }

        private void Update()
        {
            // 每个窗口只处理自己角色的输入，其他角色的位置由 NetworkTransform 更新。
            if (!networkTransform.isOwner)
                return;

            Local = this;
            if (!Application.isFocused)
                return;

            var direction = new Vector3(Input.GetAxisRaw("Horizontal"), 0f, Input.GetAxisRaw("Vertical"));
            if (direction.sqrMagnitude > 0f)
                transform.rotation = Quaternion.LookRotation(direction);

            var position = transform.position + Vector3.ClampMagnitude(direction, 1f) * (speed * Time.deltaTime);
            position.x = Mathf.Clamp(position.x, -movementLimits.x, movementLimits.x);
            position.z = Mathf.Clamp(position.z, -movementLimits.y, movementLimits.y);
            transform.position = position;
        }

        private void LateUpdate()
        {
            // 两端都根据实际位移播放跑步动画；短暂延迟吸收网络插值帧之间的停顿。
            var position = transform.position;
            if ((position - lastPosition).sqrMagnitude > 0.000001f)
                movingUntil = Time.time + 0.12f;
            lastPosition = position;
            animator.SetBool(Moving, Time.time < movingUntil);
        }

        private void OnDisable()
        {
            if (Local == this)
                Local = null;
        }
    }
}
