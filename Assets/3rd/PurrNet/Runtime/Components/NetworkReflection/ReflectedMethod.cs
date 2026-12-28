using System;
using System.Reflection;
using PurrNet.Logging;

namespace PurrNet
{
    internal class ReflectedMethod
    {
        public readonly string name;
        public readonly ReflectionRPCType rpcType;
        // The serializer follows concrete array fields to discover wire types.
        // These reflection caches are local and have no network representation.
        private readonly Array _methods;
        private readonly Array _parameters;

        public ReflectedMethod(UnityEngine.Object target, ReflectionMethodData data)
        {
            var type = target.GetType();
            name = data.name;
            rpcType = data.rpcType;
            var methods = data.FindCandidates(type);
            _methods = methods;
            _parameters = Array.ConvertAll(methods, method => method.GetParameters());
            if (_methods.Length == 0)
                PurrLogger.LogError($"No supported method '{name}' found on {type.Name}", target);
        }

        // Only the slot and boxed values travel over the wire. Never infer an
        // overload from enumeration order when the payload is ambiguous.
        public MethodInfo Resolve(object[] args)
        {
            MethodInfo best = null;
            int bestScore = -1;
            var methods = (MethodInfo[])_methods;
            var parameters = (ParameterInfo[][])_parameters;
            for (int i = 0; i < methods.Length; i++)
            {
                int score = Match(parameters[i], args);
                if (score < 0 || score < bestScore) continue;
                best = score == bestScore ? null : methods[i];
                bestScore = score;
            }
            return best;
        }

        private static int Match(ParameterInfo[] parameters, object[] args)
        {
            if (parameters.Length != (args?.Length ?? 0)) return -1;
            int exact = 0;
            for (int i = 0; i < parameters.Length; i++)
            {
                var type = parameters[i].ParameterType;
                var arg = args[i];
                if (arg == null)
                {
                    if (type.IsValueType && Nullable.GetUnderlyingType(type) == null) return -1;
                }
                else if (type == arg.GetType()) exact++;
                else if (!type.IsInstanceOfType(arg)) return -1;
            }
            return exact;
        }
    }
}
