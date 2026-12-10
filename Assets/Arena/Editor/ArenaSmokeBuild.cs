namespace LearnPurrnet.Arena.Editor
{
    public static class ArenaSmokeBuild
    {
        public static void BuildAcceptancePair()
        {
            Build();
            ArenaBuild.Development();
        }

        [UnityEditor.MenuItem("Arena/Build acceptance client")]
        public static void Build() => ArenaBuild.Build("obj/ArenaQA/Client/Probe.exe", "ARENA_SMOKE", "ARENA_DEV",
                                                       "SIMULATE_NETWORK");
    }
}
