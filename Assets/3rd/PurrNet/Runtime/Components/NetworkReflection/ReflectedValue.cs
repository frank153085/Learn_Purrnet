using System;
using PurrNet.Logging;

namespace PurrNet
{
    internal sealed class ReflectedValue
    {
        readonly Action<object> _setter;
        readonly Func<object> _getter;
        public readonly Type valueType;
        public readonly string name;

        private bool _readFailed;
        private bool _writeFailed;
        private bool _received;

        public bool isValid => _getter != null && _setter != null;
        public object lastValue { get; private set; }

        public ReflectedValue(UnityEngine.Object target, ReflectionData data)
        {
            var type = target.GetType();

            name = data.name;
            _setter = data.GetSetter(target, type, out valueType);
            _getter = data.GetGetter(target, type);
            if (!isValid)
            {
                PurrLogger.LogError($"Cannot track {type.Name}.{name}: missing readable or writable instance member.", target);
                return;
            }
            Update();
        }

        // Retry a failing accessor without blocking other slots or logging every tick.
        public bool Update()
        {
            if (!isValid) return false;
            try
            {
                var value = _getter();
                _readFailed = false;
                if (Equals(value, lastValue)) return false;
                lastValue = value;
                return true;
            }
            catch (Exception e)
            {
                if (!_readFailed)
                    PurrLogger.LogError($"Cannot read {name}: {e.GetBaseException().Message}");
                _readFailed = true;
                return false;
            }
        }

        public bool TrySample(out object value)
        {
            Update();
            value = lastValue;
            return isValid && !_readFailed;
        }

        public bool SetValue(object value)
        {
            if (!isValid || (_received && Equals(value, lastValue))) return false;
            try
            {
                _setter(value);
                _received = true;
                _writeFailed = false;
                lastValue = value;
                return true;
            }
            catch (Exception e)
            {
                if (!_writeFailed)
                    PurrLogger.LogError($"Cannot write {name}: {e.GetBaseException().Message}");
                _writeFailed = true;
                return false;
            }
        }
    }
}
