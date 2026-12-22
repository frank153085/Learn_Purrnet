namespace PurrNet
{
    [DontPack]
    internal struct NetworkQualityTransition
    {
        private const int MIN_QUALITY_TICKS = 3;

        private float _transitionStarted;
        private int _transitionTicks;

        public bool isActive { get; private set; }

        public static NetworkQualityTransition Create() => new NetworkQualityTransition { _transitionStarted = -1f };

        public void ResetTransition()
        {
            _transitionStarted = -1f;
            _transitionTicks = 0;
        }

        public bool Deactivate()
        {
            if (!isActive)
                return false;

            isActive = false;
            return true;
        }

        public bool Update(int value, int threshold, int recoveryThreshold, float now, float duration)
        {
            bool shouldChange = isActive ? value <= recoveryThreshold : value >= threshold;
            if (!shouldChange)
            {
                ResetTransition();
                return false;
            }

            if (duration <= 0f)
            {
                isActive = !isActive;
                ResetTransition();
                return true;
            }

            if (_transitionStarted < 0f)
            {
                _transitionStarted = now;
                _transitionTicks = 0;
            }

            _transitionTicks++;
            if (now - _transitionStarted < duration || _transitionTicks < MIN_QUALITY_TICKS)
                return false;

            isActive = !isActive;
            ResetTransition();
            return true;
        }
    }
}
