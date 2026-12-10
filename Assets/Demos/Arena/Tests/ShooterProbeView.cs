namespace LearnPurrnet.Arena.Tests
{
    internal static class ShooterProbeView
    {
        internal static ArenaPlay Shooter(this ArenaLobby lobby) => lobby.ActiveView as ArenaPlay;
        internal static MatchView ShooterFrame(this ArenaLobby lobby)
        {
            var play = lobby.Shooter();
            return play ? play.Frame : default;
        }
    }
}
