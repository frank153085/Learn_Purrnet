using System;
using System.Reflection;
using PurrNet.Pooling;
using PurrNet.Utils;

namespace PurrNet.Packing
{
    // The packer and RPC manifests have process lifetime. Explicit registrations
    // (e.g. editor tooling) can be replayed without clearing either manifest.
    internal static class PackerRegistration
    {
        private static bool _initialized;

        public static void Initialize()
        {
            if (_initialized) return;
            _initialized = true;
            Hasher.ClearState();
            Manifest.Clear();
            RegisterAll();
        }

        public static void RegisterAll()
        {
            var runtime = typeof(RegisterPackersAttribute).Assembly.GetName().Name;
            using var methods = DisposableList<(MethodInfo method, int priority)>.Create(128);
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (!ReferencesRuntime(assembly, runtime)) continue;

                var index = assembly.GetType(PackerRegistrationEntry.IndexTypeName, false);
                if (index != null)
                    CollectIndex(index, methods);
                else
                    CollectByReflection(assembly, methods);
            }

            methods.list.Sort((a, b) => a.priority.CompareTo(b.priority));
            for (int i = 0; i < methods.Count; ++i)
                methods[i].method.Invoke(null, null);
        }

        private static bool ReferencesRuntime(Assembly assembly, string runtime)
        {
            if (assembly == null) return false;
            try
            {
                if (assembly.GetName().Name == runtime) return true;
                foreach (var reference in assembly.GetReferencedAssemblies())
                    if (reference.Name == runtime) return true;
            }
            catch { return false; }
            return false;
        }

        // A generated index is authoritative. Invalid indices must fail startup
        // instead of silently registering a different set by reflection.
        private static void CollectIndex(Type index, DisposableList<(MethodInfo, int)> methods)
        {
            var get = index.GetMethod(PackerRegistrationEntry.IndexMethodName, BindingFlags.Public | BindingFlags.Static);
            var entries = (PackerRegistrationEntry[])get.Invoke(null, null);
            foreach (var entry in entries)
            {
                var method = (MethodInfo)MethodBase.GetMethodFromHandle(entry.method, entry.declaringType);
                methods.Add((method, entry.priority));
            }
        }

        private static void CollectByReflection(Assembly assembly, DisposableList<(MethodInfo, int)> methods)
        {
            Type[] types;
            try { types = assembly.GetTypes(); }
            catch (ReflectionTypeLoadException ex) { types = ex.Types ?? Array.Empty<Type>(); }
            catch { return; }

            foreach (var type in types)
            {
                if (type == null || !type.IsAbstract || !type.IsSealed) continue;
                MethodInfo[] candidates;
                try { candidates = type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic); }
                catch { continue; }

                foreach (var method in candidates)
                {
                    var registration = FindRegistration(method);
                    if (registration != null)
                        methods.Add((method, registration.priority));
                }
            }
        }

        private static RegisterPackersAttribute FindRegistration(MethodInfo method)
        {
            // One attribute can belong to an unavailable optional dependency.
            // Skip that method without losing the rest of its assembly.
            try
            {
                foreach (var attribute in method.GetCustomAttributes(false))
                    if (attribute is RegisterPackersAttribute registration)
                        return registration;
            }
            catch { return null; }
            return null;
        }
    }
}
