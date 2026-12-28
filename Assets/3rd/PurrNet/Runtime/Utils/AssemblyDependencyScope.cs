using System;
using System.Collections.Generic;
using System.Reflection;

namespace PurrNet.Utils
{
    public static class AssemblyDependencyScope
    {
        // A subclass must depend on its base type's assembly, possibly through
        // another assembly or a type forwarder. Unresolved references stay eligible.
        public static HashSet<Assembly> Find(Assembly[] loaded, Assembly target)
        {
            var names = new Dictionary<Assembly, string>();
            var references = ReadReferences(loaded, names);
            var eligible = FindDependents(references, target.GetName().Name);
            var result = new HashSet<Assembly>();
            foreach (var assembly in loaded)
            {
                if (assembly == null) continue;
                if (assembly == target || !names.TryGetValue(assembly, out var name) || eligible.Contains(name))
                    result.Add(assembly);
            }
            return result;
        }

        private static Dictionary<string, string[]> ReadReferences(Assembly[] loaded, Dictionary<Assembly, string> names)
        {
            var references = new Dictionary<string, string[]>(StringComparer.Ordinal);
            for (int i = 0; i < loaded.Length; i++)
            {
                var assembly = loaded[i];
                if (assembly == null || names.ContainsKey(assembly)) continue;
                string name;
                try { name = assembly.GetName().Name; }
                catch { continue; }
                if (name == null) continue;
                names[assembly] = name;
                if (references.ContainsKey(name))
                {
                    // Multiple load contexts or versions cannot be distinguished by
                    // simple names alone. Keep them and their dependents eligible.
                    references[name] = null;
                    continue;
                }
                try
                {
                    var dependencies = assembly.GetReferencedAssemblies();
                    var dependencyNames = new string[dependencies.Length];
                    for (int j = 0; j < dependencies.Length; j++)
                        dependencyNames[j] = dependencies[j].Name;
                    references[name] = dependencyNames;
                }
                catch { references[name] = null; }
            }

            return references;
        }

        private static HashSet<string> FindDependents(Dictionary<string, string[]> references, string target)
        {
            // Walk the reverse graph once, including unresolved and ambiguous names.
            // A closed cycle with no path to the target remains ineligible.
            var dependents = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var eligible = new HashSet<string>(StringComparer.Ordinal);
            var pending = new Queue<string>();
            void Include(string name)
            {
                if (eligible.Add(name)) pending.Enqueue(name);
            }

            Include(target);
            foreach (var pair in references)
            {
                if (pair.Value == null)
                {
                    Include(pair.Key);
                    continue;
                }

                foreach (var dependency in pair.Value)
                {
                    if (dependency == null || !references.ContainsKey(dependency))
                    {
                        Include(pair.Key);
                        break;
                    }
                    if (!dependents.TryGetValue(dependency, out var list))
                        dependents[dependency] = list = new List<string>();
                    list.Add(pair.Key);
                }
            }

            while (pending.Count > 0)
            {
                if (!dependents.TryGetValue(pending.Dequeue(), out var list)) continue;
                foreach (var name in list) Include(name);
            }

            return eligible;
        }
    }
}
