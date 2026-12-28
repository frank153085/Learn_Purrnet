using System;
using System.Reflection;

namespace PurrNet
{
    [Serializable]
    public struct ReflectionMethodData
    {
        public string name;
        public ReflectionRPCType rpcType;

        public MethodInfo GetMethod(Type reflectionType)
        {
            var methods = FindCandidates(reflectionType);
            return methods.Length == 1 ? methods[0] : null;
        }

        internal MethodInfo[] FindCandidates(Type reflectionType)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic |
                                       BindingFlags.Instance | BindingFlags.DeclaredOnly;
            var methodName = name;
            return Array.FindAll(reflectionType.GetMethods(flags), method =>
                method.Name == methodName && method.ReturnType == typeof(void) &&
                !method.IsSpecialName && !method.IsAbstract && !method.IsGenericMethod &&
                !Array.Exists(method.GetParameters(), p => p.ParameterType.IsByRef || p.ParameterType.IsPointer));
        }
    }
}
