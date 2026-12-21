#pragma once
#include "LiveNiteChannel.h"

namespace LiveNite
{
    inline int countdownSeconds = 10;
    // Keep the storm away for the whole match. The host can change this during the match.
    inline bool noStorm = false;
    inline void ApplySettings()
    {
        countdownSeconds = config->seconds;
        StartingShield = static_cast<float>(config->shield);
        AmountOfHealthSiphon = config->siphon;
        Globals::bInfiniteMaterials = (config->flags & 1) != 0;
        Globals::bInfiniteAmmo = (config->flags & 2) != 0;
        noStorm = (config->flags & 4) != 0;
    }

    // ServerPlaylist.cs names the same playlists for the lobby. Change both together.
    inline void ConfigureMatch()
    {
        ApplySettings();
        WarmupRequiredPlayerCount = config->minimumPlayers;
        Globals::bGoingToPlayEvent = HasEvent();
        if (config->playlist == 1) PlaylistName = "/Game/Athena/Playlists/Playlist_DefaultDuo.Playlist_DefaultDuo";
        if (config->playlist == 2) PlaylistName = "/Game/Athena/Playlists/Playlist_DefaultSquad.Playlist_DefaultSquad";
        // These shows check for their own playlist on the server and in every player's game.
        if ((config->Showtime() && Globals::bGoingToPlayEvent) || config->Galileo())
            PlaylistName = "/Game/Athena/Playlists/Music/Playlist_Music_High.Playlist_Music_High";
        if (config->Fritter()) PlaylistName = "/Game/Athena/Playlists/Fritter/Playlist_Fritter_High.Playlist_Fritter_High";
        // The ice monsters only animate on players' screens when the playlist turns on animation sharing.
        if (config->version == 720 && Globals::bGoingToPlayEvent && config->playlist >= 0 && config->playlist <= 2)
        {
            static const char* ice[] = { "Solo", "Duo", "Squad" };
            PlaylistName = std::format("/Game/Athena/Playlists/Deimos/Playlist_Deimos_{0}_Winter.Playlist_Deimos_{0}_Winter", ice[config->playlist]);
        }
    }
}
