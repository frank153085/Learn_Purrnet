using UnityEngine;

namespace LearnPurrnet.Arena
{
    public sealed class ArenaFighterView : MonoBehaviour
    {
        [System.Serializable]
        public sealed class WeaponMount
        {
            public Transform weapon, muzzle, rightGrip, leftGrip;
        }

        public Animator animator;
        public Transform torso, rightUpper, rightLower, rightHand, leftUpper, leftLower, leftHand;
        public WeaponMount rifle, launcher;
        public Renderer shoulderPad;
        public bool dummy;
        public FighterState State { get; private set; }
        public Transform Barrel => (State.gun == Gun.Rifle ? rifle : launcher).muzzle;
        static readonly int Moving = Animator.StringToHash("Moving");
        float recoil;

        public void Kick(Gun gun) => recoil = gun == Gun.Rifle ? 6f : 13f;

        public void Apply(FighterState state)
        {
            State = state;
            transform.position = state.position;
            animator.SetBool(Moving, state.moving && !dummy);
            rifle.weapon.gameObject.SetActive(!dummy && state.gun == Gun.Rifle);
            launcher.weapon.gameObject.SetActive(!dummy && state.gun == Gun.Launcher);
        }

        public void Tint(Color color)
        {
            var block = new MaterialPropertyBlock();
            block.SetColor("_Color", color);
            shoulderPad.SetPropertyBlock(block);
        }

        public void React(bool defeated)
        {
            animator.Play(defeated ? "Death" : "HitReact", 0, 0);
        }

        public void Revive() => animator.Play("Idle", 0, 0);

        private void LateUpdate()
        {
            if (dummy || State.health <= 0)
                return;
            var aim = State.aim.sqrMagnitude > .01f ? State.aim.normalized : Vector2.right;
            int facing = aim.x < 0 ? -1 : 1;
            animator.transform.localRotation = Quaternion.Euler(0, 90 * facing, 0);
            float pitch = Mathf.Atan2(aim.y, Mathf.Abs(aim.x)) * Mathf.Rad2Deg;
            recoil = Mathf.MoveTowards(recoil, 0, 85f * Time.deltaTime);
            torso.rotation =
                Quaternion.AngleAxis((Mathf.Clamp(pitch * .4f, -32f, 32f) + recoil) * facing, Vector3.forward) *
                torso.rotation;
            var mount = State.gun == Gun.Rifle ? rifle : launcher;
            Vector3 tip = ArenaMap.Muzzle(State.position, aim, State.gun);
            tip.z = animator.transform.right.z * .16f;
            Vector3 up = new Vector3(-aim.y * facing, aim.x * facing, 0);
            var orientation = Quaternion.LookRotation(aim, up);
            Align(mount, tip, orientation);
            SolveArm(rightUpper, rightLower, rightHand, mount.rightGrip.position,
                     Vector3.down + animator.transform.right * .5f);
            // The weapon is parented to the right hand. Restore its calibrated barrel after the IK rotation.
            Align(mount, tip, orientation);
            SolveArm(leftUpper, leftLower, leftHand, mount.leftGrip.position,
                     Vector3.down - animator.transform.right * .45f);
        }

        static void Align(WeaponMount mount, Vector3 tip, Quaternion orientation)
        {
            mount.weapon.rotation = orientation * Quaternion.Inverse(mount.muzzle.localRotation);
            mount.weapon.position += tip - mount.muzzle.position;
        }

        static void SolveArm(Transform upper, Transform lower, Transform hand, Vector3 goal, Vector3 pole)
        {
            Vector3 delta = goal - upper.position;
            if (delta.sqrMagnitude < .00001f)
                return;
            float a = Vector3.Distance(upper.position, lower.position);
            float b = Vector3.Distance(lower.position, hand.position);
            float length = Mathf.Clamp(delta.magnitude, Mathf.Abs(a - b) + .0001f, a + b - .0001f);
            var axis = delta.normalized;
            var bend = Vector3.ProjectOnPlane(pole, axis).normalized;
            float along = (a * a + length * length - b * b) / (2 * length);
            var elbow = axis * along + bend * Mathf.Sqrt(Mathf.Max(0, a * a - along * along));
            upper.rotation = Quaternion.FromToRotation(lower.position - upper.position, elbow) * upper.rotation;
            lower.rotation =
                Quaternion.FromToRotation(hand.position - lower.position, goal - lower.position) * lower.rotation;
        }
    }
}
