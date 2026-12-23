using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using PurrNet.Utils;

namespace PurrNet.Codegen
{
    internal class CodegenSettings
    {
        const string PATH = "ProjectSettings/PurrNetSettings.asset";
        internal const string DefaultReflectionCachePath = "Assets/PurrNet/ReflectionRPCTargets.txt";

        public StripCodeMode stripCodeMode = StripCodeMode.DoNotStrip;
        public GuardFailureAction guardFailureAction = GuardFailureAction.ReturnDefault;
        [JsonProperty("reflectionCachePath")]
        private string _reflectionCachePath;

        public string ReflectionCachePath => string.IsNullOrEmpty(_reflectionCachePath)
            ? DefaultReflectionCachePath
            : _reflectionCachePath;

        public bool stripServerCode => stripCodeMode != StripCodeMode.DoNotStrip;

        public static CodegenSettings Read(IEnumerable<string> hintPaths) =>
            ReadFromRoot(PurrProjectPaths.GetRoot(hintPaths));

        private static CodegenSettings ReadFromRoot(string root)
        {
            var path = Path.Combine(root, PATH);
            if (!File.Exists(path))
                return new CodegenSettings();

            return JsonConvert.DeserializeObject<CodegenSettings>(File.ReadAllText(path)) ?? new CodegenSettings();
        }

        // A reference can point at another project. Its settings are optional.
        internal static string ReadFallbackCachePath(string root)
        {
            try
            {
                return ReadFromRoot(root).ReflectionCachePath;
            }
            catch (System.Exception e) when (e is IOException || e is System.UnauthorizedAccessException || e is JsonException)
            {
                return DefaultReflectionCachePath;
            }
        }
    }
}
