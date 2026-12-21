namespace LiveNite.Backend.PrivateServer;

// The playlist the game server runs for each choice, as ConfigureMatch in tools/HeadlessServer/LiveNiteRules.h
// picks it. Change both together. The lobby lists and selects the same one (LoginServer, LiveNite.Client.dll),
// so this is the name inside the playlist (its PlaylistName), which is usually the file's name too.
public static class ServerPlaylist
{
    public static string For(int version, MatchPlaylist playlist) => (version, playlist) switch
    {
        // The file is Playlist_Fritter_High, but it names itself Playlist_Fritter_64.
        (1261, MatchPlaylist.EventTeams) => "Playlist_Fritter_64",
        (730 or 1040 or 1130, MatchPlaylist.EventTeams) => "Playlist_Music_High",
        // 7.20 always has its event, and the ice monsters need these.
        (720, MatchPlaylist.Solo) => "Playlist_Deimos_Solo_Winter",
        (720, MatchPlaylist.Duos) => "Playlist_Deimos_Duo_Winter",
        (720, MatchPlaylist.Squads) => "Playlist_Deimos_Squad_Winter",
        (_, MatchPlaylist.Duos) => "Playlist_DefaultDuo",
        (_, MatchPlaylist.Squads) => "Playlist_DefaultSquad",
        _ => "Playlist_DefaultSolo"
    };
}