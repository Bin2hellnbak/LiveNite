#pragma once
// LiveNite.Client.dll: the same source built with LIVENITE_CLIENT, loaded into the player's game.
// It changes no game files. It relights the lobby, and on 6.21 makes sure the player can drift around inside
// the butterfly, and that the new lake loads afterwards. It also corrects the glider's name in the prompt.
// On 11.30 it plays the player's own video on the big screen, if they chose one in LiveNite.
// On 8.51 it keeps the vault's sound from starting again after The Unvaulting.
// On 10.40 it makes the lobby show only the black hole after The End, as Epic's servers did.
// On every version it selects the mode LiveNite's server runs in the lobby, as if the player had picked it last.
//
// On 5.41 and 6.21 the lobby camera switches the lobby lights on when it is shown. The first time, that does
// not work, so the lobby stayed dark until another tab was opened and the camera was shown again. This shows
// it again without the player having to.
//
// The game's own code is left as it is: the 5.41 client closed when a function in it was patched.
// Instead, a Windows timer runs on the game's thread, and the camera's two blueprint events are pointed here.
#include <Windows.h>
#include <cmath>
#include <filesystem>
#include <format>
#include <fstream>
#include <unordered_set>
#include <vector>

namespace LiveNite {
using BlueprintEvent = void(*)(UObject* object, void* stack, void* result);
// UFunction::Func in Unreal 4.20 and 4.21, which 4.5, 5.41 and 6.21 use. 8.51 uses Unreal 4.22 and 11.30 uses 4.24.
constexpr int EventOffset = 0xB0, EventOffset424 = 0xC0;
inline int eventOffset = EventOffset;
// Milliseconds after a camera first appears. The second is for a PC that is still loading at the first.
constexpr ULONGLONG RelightTimes[] = { 1500, 6000 };

inline UFunction* cameraShown = nullptr;
inline UObject* lobbyCamera = nullptr;
inline ULONGLONG firstShown = 0;
inline int relights = 0;
inline DWORD gameThread = 0;
inline volatile UINT_PTR timer = 0;
inline BlueprintEvent runBlueprint = nullptr;
inline void (*processEvent)(UObject*, UFunction*, void*) = nullptr;

inline BlueprintEvent& EventOf(UFunction* function) { return *(BlueprintEvent*)(__int64(function) + eventOffset); }

inline void OnCameraShown(UObject* object, void* stack, void* result) {
    runBlueprint(object, stack, result);
    if (object == lobbyCamera) return;
    lobbyCamera = object;
    firstShown = GetTickCount64();
    relights = 0;
}

// Coming back from another tab lights the lobby by itself.
inline void OnCameraHidden(UObject* object, void* stack, void* result) {
    runBlueprint(object, stack, result);
    if (object == lobbyCamera) firstShown = 0;
}

// The lobby blueprints load with the lobby and leave with it, so look them up again each time.
inline void FindLobbyEvents() {
#define CAMERA L"/Game/Environments/FrontEnd/Blueprints/FortnitePartyBackdrop_Camera.FortnitePartyBackdrop_Camera_C:"
    auto shown = FindObject<UFunction>(CAMERA L"OnActivated");
    auto hidden = FindObject<UFunction>(CAMERA L"OnDeactivated");
#undef CAMERA
    const bool ready = shown && hidden;
    if (ready && shown == cameraShown && EventOf(shown) == OnCameraShown && EventOf(hidden) == OnCameraHidden) return;
    lobbyCamera = nullptr;
    firstShown = 0;
    cameraShown = nullptr;
    if (!ready) return;
    // Every blueprint event starts at the same engine function. Anything else here is not what it should be.
    const auto original = [](UFunction* function) {
        const auto event = EventOf(function);
        return event == OnCameraShown || event == OnCameraHidden ? runBlueprint : event;
    };
    const auto run = original(shown);
    if (!run || original(hidden) != run) return;
    runBlueprint = run;
    EventOf(shown) = OnCameraShown;
    EventOf(hidden) = OnCameraHidden;
    cameraShown = shown;
}

// Where a property sits in its object in Unreal 4.20 to 4.24. Less than 0 if the game has no such property.
inline int PropertyAt(const wchar_t* path) {
    const auto property = FindObject<UObject>(path);
    return property ? *(int*)(__int64(property) + 0x44) : -1;
}
inline std::wstring LogFile(const wchar_t* name) {
    HMODULE self = nullptr;
    wchar_t path[MAX_PATH]{};
    GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT, (LPCWSTR)&eventOffset, &self);
    GetModuleFileNameW(self, path, MAX_PATH);
    return (std::filesystem::path(path).parent_path().parent_path() / L"Logs" / name).wstring();
}
// Writes a line with the time of day. The first line of a match starts the file again.
inline void ReportTimed(const wchar_t* name, bool& first, const std::string& line) {
    SYSTEMTIME time{};
    GetLocalTime(&time);
    std::ofstream(LogFile(name), first ? std::ios::trunc : std::ios::app)
        << std::format("{:02}:{:02}:{:02} ", time.wHour, time.wMinute, time.wSecond) << line << '\n';
    first = false;
}
inline void Report(const std::string& line, bool first) {
    static const std::wstring file = LogFile(L"client-butterfly.log");
    std::ofstream(file, first ? std::ios::trunc : std::ios::app) << line << '\n';
}

// Inside the butterfly the server sets the player flying. This makes sure their own game agrees, and that it
// listens to the movement keys. The game locks those keys itself near the end, so this stops well before.
constexpr ULONGLONG DriftTime = 60000;
inline ULONGLONG insideSince = 0;
inline void KeepDrifting() {
    static ULONGLONG next = 0;
    const auto now = GetTickCount64();
    if (now < next) return;
    next = now + 200;
#define BUTTERFLY L"/Game/Athena/Prototype/Blueprints/Island/BP_Butterfly.BP_Butterfly_C:"
    const auto butterfly = FindObject<UObject>(L"/Game/Athena/Maps/Athena_POI_Foundations.Athena_POI_Foundations:PersistentLevel.BP_Butterfly_4");
    const int state = butterfly ? PropertyAt(BUTTERFLY L"SequenceState") : -1;
    const int local = state < 0 ? -1 : PropertyAt(BUTTERFLY L"LocalPlayerController");
#undef BUTTERFLY
    if (local < 0 || *(int*)(__int64(butterfly) + state) != 1) { insideSince = 0; return; }
    const auto controller = *(UObject**)(__int64(butterfly) + local);
    static const int pawnAt = PropertyAt(L"/Script/Engine.Controller:Pawn");
    static const int movementAt = PropertyAt(L"/Script/Engine.Character:CharacterMovement");
    static const int modeAt = PropertyAt(L"/Script/Engine.CharacterMovementComponent:MovementMode");
    static const int speedAt = PropertyAt(L"/Script/Engine.CharacterMovementComponent:MaxFlySpeed");
    static const int velocityAt = PropertyAt(L"/Script/Engine.MovementComponent:Velocity");
    static const int pressedAt = PropertyAt(L"/Script/Engine.Pawn:LastControlInputVector");
    static const int inputAt = PropertyAt(L"/Script/Engine.Actor:InputComponent");
    static const int animationAt = PropertyAt(L"/Script/FortniteGame.FortPlayerPawn:AnimBPOverride");
    static const auto isIgnored = FindObject<UFunction>(L"/Script/Engine.Controller:IsMoveInputIgnored");
    static const auto listen = FindObject<UFunction>(L"/Script/Engine.Controller:ResetIgnoreMoveInput");
    static const auto enable = FindObject<UFunction>(L"/Script/Engine.Actor:EnableInput");
    static const auto setMode = FindObject<UFunction>(L"/Script/Engine.CharacterMovementComponent:SetMovementMode");
    if (!controller || pawnAt < 0 || movementAt < 0 || modeAt < 0 || speedAt < 0 || velocityAt < 0 || pressedAt < 0 || inputAt < 0 || animationAt < 0
        || !isIgnored || !listen || !enable || !setMode) return;
    const auto pawn = *(UObject**)(__int64(controller) + pawnAt);
    const auto movement = pawn ? *(UObject**)(__int64(pawn) + movementAt) : nullptr;
    if (!movement) return;
    const bool first = insideSince == 0;
    if (first) insideSince = now;
    if (now - insideSince > DriftTime) return;

    unsigned char ignored[16]{};
    processEvent(controller, isIgnored, ignored);
    auto& mode = *(unsigned char*)(__int64(movement) + modeAt);
    auto& speed = *(float*)(__int64(movement) + speedAt);
    const int modeBefore = mode;
    const float speedBefore = speed;
    const bool hasInput = *(UObject**)(__int64(pawn) + inputAt) != nullptr;
    // The player arrives a moment after the event says so. Until then they still walk on the map.
    if (now - insideSince >= 1500) {
        constexpr unsigned char flying = 5;
        unsigned char params[16]{ flying, 0 }, none[16]{};
        if (mode != flying) processEvent(movement, setMode, params);
        if (speed < 1.f) speed = 600.f;
        if (ignored[0]) processEvent(controller, listen, none);
        static ULONGLONG enabledFor = 0;
        if (enabledFor != insideSince) {
            enabledFor = insideSince;
            UObject* who[2]{ controller, nullptr };
            processEvent(pawn, enable, who);
        }
    }
    static ULONGLONG reported = 0;
    if (!first && now - reported < 2000) return;
    reported = now;
    const auto velocity = (float*)(__int64(movement) + velocityAt), pressed = (float*)(__int64(pawn) + pressedAt);
    const auto animation = *(UObject**)(__int64(pawn) + animationAt);
    Report(std::format("{:>5} ms  mode {}  speed {}  keys ignored {}  input ready {}  floating animation {}  pressed {:.2f} {:.2f} {:.2f}  velocity {:.0f} {:.0f} {:.0f}",
        now - insideSince, modeBefore, speedBefore, ignored[0] != 0, hasInput, animation != nullptr, pressed[0], pressed[1], pressed[2], velocity[0], velocity[1], velocity[2]), first);
}

inline std::string PathOf(UObject* object) {
    static const auto name = FindObject<UFunction>(L"/Script/Engine.KismetSystemLibrary:GetPathName");
    static const auto library = FindObject<UObject>(L"/Script/Engine.Default__KismetSystemLibrary");
    struct { UObject* object; wchar_t* text; int length, size; } params{ object };
    if (!name || !library || !object) return "nothing";
    processEvent(library, name, &params);
    std::string path;
    for (int i = 0; params.text && i < params.length - 1; ++i) path += params.text[i] < 128 ? (char)params.text[i] : '?';
    return path;
}

// Writes down what stands around the player and whether it can be seen, each thing once.
inline void ReportNearby(UObject* pawn, ULONGLONG since) {
    static const auto all = FindObject<UFunction>(L"/Script/Engine.GameplayStatics:GetAllActorsOfClass");
    static const auto library = FindObject<UObject>(L"/Script/Engine.Default__GameplayStatics");
    static const auto where = FindObject<UFunction>(L"/Script/Engine.Actor:K2_GetActorLocation");
    static const auto drawn = FindObject<UFunction>(L"/Script/Engine.Actor:WasRecentlyRendered");
    static const auto hidden = FindObject<UObject>(L"/Script/Engine.Actor:bHidden");
    static UObject* const kinds[] = { FindObject<UObject>(L"/Script/FortniteGame.BuildingSMActor"), FindObject<UObject>(L"/Script/FortniteGame.FortStaticMeshActor") };
    static std::unordered_set<std::string> written;
    if (!all || !library || !where || !hidden || !drawn || written.size() >= 600) return;
    float at[4]{};
    processEvent(pawn, where, at);
    for (const auto kind : kinds) {
        if (!kind) continue;
        struct { UObject* world; UObject* kind; UObject** found; int count, size; } list{ pawn, kind };
        processEvent(library, all, &list);
        for (int i = 0; list.found && i < list.count; ++i) {
            const auto thing = list.found[i];
            if (!thing) continue;
            float there[4]{};
            processEvent(thing, where, there);
            const float x = there[0] - at[0], y = there[1] - at[1], z = there[2] - at[2];
            if (x * x + y * y + z * z > 1500.f * 1500.f) continue;
            const auto bits = (unsigned char*)(__int64(hidden) + 0x70);
            const bool isHidden = (*(unsigned char*)(__int64(thing) + *(int*)(__int64(hidden) + 0x44) + bits[1]) & bits[2]) != 0;
            struct { float tolerance; bool drawn; } recent{ 4.f, false };
            processEvent(thing, drawn, &recent);
            auto line = std::format("{} hidden {} drawn {}", PathOf(thing), isHidden, recent.drawn);
            if (written.size() < 600 && written.insert(line).second)
                Report(std::format("near {:>6} ms  {} at {:.0f} {:.0f} {:.0f}", since, line, there[0], there[1], there[2]), false);
        }
    }
}

// After Butterfly the player's own game has to load the new lake and the eight pieces inside it as well. This
// writes down which ones it has, and asks again for a piece that is switched on but missing.
inline void CheckLake() {
    static ULONGLONG next = 0, since = 0, nextReport = 0;
    const auto now = GetTickCount64();
    if (now < next) return;
    next = now + 250;
    const auto butterfly = FindObject<UObject>(L"/Game/Athena/Maps/Athena_POI_Foundations.Athena_POI_Foundations:PersistentLevel.BP_Butterfly_4");
    const int state = butterfly ? PropertyAt(L"/Game/Athena/Prototype/Blueprints/Island/BP_Butterfly.BP_Butterfly_C:SequenceState") : -1;
    if (state < 0) { since = 0; return; }
#define INSIDE L"/Temp/Game/Athena/Maps/POI/Athena_POI_Lake_003_19f667d8.Athena_POI_Lake_003:PersistentLevel."
    static constexpr const wchar_t* paths[] = {
        L"/Game/Athena/Maps/Athena_POI_Foundations.Athena_POI_Foundations:PersistentLevel.LF_Lake2",
        INSIDE L"LF_Athena_POI_25x25_2", INSIDE L"LF_Athena_POI_25x27_2", INSIDE L"LF_1x1_Foundation51_2",
        INSIDE L"BuildingFoundation3x32", INSIDE L"BuildingFoundation3x33", INSIDE L"BuildingFoundation3x34",
        INSIDE L"BuildingFoundation3x35", INSIDE L"BuildingFoundation3x36" };
    static constexpr const char* names[] = { "whole lake", "rocks", "crater", "shack", "house", "ranger station", "camp", "factory", "warehouse" };
#undef INSIDE
    // What the server calls each level. A game that was never told can still look for the right one.
#define LEVELS L"/Temp/Game/Athena/Maps/"
    static constexpr const wchar_t* levels[] = {
        LEVELS L"POI/Athena_POI_Lake_003_19f667d8", LEVELS L"POI/Athena_POI_Lake_003b_59ac2dcf", LEVELS L"POI/Athena_POI_Lake_003c_a4e9cb20",
        LEVELS L"Buildings/1x1/Athena_REM_1x1_Shack_c_2e2551ee", LEVELS L"Buildings/3x3/Athena_SUB_3x3_House_l_2e9cc5af",
        LEVELS L"Buildings/3x3/Athena_REM_3x3_RangerStation_d_35e4260f", LEVELS L"Buildings/3x3/Athena_REM_3x3_Camp_b_9ffa8690",
        LEVELS L"Buildings/3x3/Athena_IND_3x3_Factory_e_54ccb797", LEVELS L"Buildings/3x3/Athena_IND_3x3_Warehouse_a_52151ee8" };
#undef LEVELS
    static_assert(std::size(levels) == std::size(paths) && std::size(names) == std::size(paths));
    static int asked[std::size(paths)]{};
    if (*(int*)(__int64(butterfly) + state) == 1) { since = now; nextReport = 0; std::fill(std::begin(asked), std::end(asked), 0); return; }
    if (!since || now - since > 240000) return;

    // The server writes the same. Where the two differ, one of them is missing something.
    static const auto getPlayer = FindObject<UFunction>(L"/Script/Engine.GameplayStatics:GetPlayerController");
    static const auto statics = FindObject<UObject>(L"/Script/Engine.Default__GameplayStatics");
    struct { UObject* world; int index; UObject* controller; } player{ butterfly, 0, nullptr };
    if (getPlayer && statics) processEvent(statics, getPlayer, &player);
    static const int pawnAt = PropertyAt(L"/Script/Engine.Controller:Pawn"), baseAt = PropertyAt(L"/Script/Engine.Character:BasedMovement");
    const auto controller = player.controller;
    const auto pawn = !controller || pawnAt < 0 ? nullptr : *(UObject**)(__int64(controller) + pawnAt);
    static UObject* lastBase = nullptr;
    static int lines = 0;
    if (const auto base = !pawn || baseAt < 0 ? nullptr : *(UObject**)(__int64(pawn) + baseAt); base && base != lastBase && lines < 300) {
        lastBase = base;
        ++lines;
        Report(std::format("lake {:>6} ms  standing on {}", now - since, PathOf(base)), false);
    }

    if (now < nextReport) return;
    nextReport = now + 4000;
    if (pawn) ReportNearby(pawn, now - since);
#define PIECE L"/Script/FortniteGame.BuildingFoundation:"
    static const int streamAt = PropertyAt(PIECE L"LevelStreamInfo");
    static const int nameAt = PropertyAt(PIECE L"LevelToStream");
    static const auto enabled = FindObject<UObject>(PIECE L"bFoundationEnabled");
    static const auto serverReady = FindObject<UObject>(PIECE L"bServerStreamedInLevel");
    static const auto load = FindObject<UFunction>(PIECE L"OnRep_LevelToStream");
#undef PIECE
    static const auto isVisible = FindObject<UFunction>(L"/Script/Engine.LevelStreaming:IsLevelVisible");
    static const auto setLoaded = FindObject<UFunction>(L"/Script/Engine.LevelStreaming:SetShouldBeLoaded");
    static const auto setVisible = FindObject<UFunction>(L"/Script/Engine.LevelStreaming:SetShouldBeVisible");
    if (streamAt < 0 || nameAt < 0 || !enabled || !serverReady || !load || !isVisible || !setLoaded || !setVisible) {
        Report("lake: a setting of the map pieces was not found", false);
        return;
    }
    for (size_t i = 0; i < std::size(paths); ++i) {
        const auto piece = FindObject<UObject>(paths[i]);
        if (!piece) {
            Report(std::format("lake {:>6} ms  {}: not in this game yet", now - since, names[i]), false);
            continue;
        }
        // A switch is one bit. Unreal 4.21 keeps which byte and which bit at the end of the property.
        const auto read = [piece](UObject* flag) {
            const auto bits = (unsigned char*)(__int64(flag) + 0x70);
            return (*(unsigned char*)(__int64(piece) + *(int*)(__int64(flag) + 0x44) + bits[1]) & bits[2]) != 0;
        };
        const auto stream = *(UObject**)(__int64(piece) + streamAt);
        unsigned char shown[16]{};
        if (stream) processEvent(stream, isVisible, shown);
        const bool on = read(enabled), ready = read(serverReady), named = *(int*)(__int64(piece) + nameAt) != 0;
        Report(std::format("lake {:>6} ms  {}: enabled {}  server ready {}  level name {}  has stream {}  visible {}  asked {}",
            now - since, names[i], on, ready, named, stream != nullptr, shown[0] != 0, asked[i]), false);
        // Leave the game time to do it by itself first.
        if (shown[0] || now - since < 12000 || asked[i] >= 8) continue;
        ++asked[i];
        if (!named) {
            static const auto toName = FindObject<UFunction>(L"/Script/Engine.KismetStringLibrary:Conv_StringToName");
            static const auto text = FindObject<UObject>(L"/Script/Engine.Default__KismetStringLibrary");
            if (!toName || !text) continue;
            const int length = (int)wcslen(levels[i]) + 1;
            struct { const wchar_t* text; int length, size; unsigned long long name; } params{ levels[i], length, length };
            processEvent(text, toName, &params);
            *(unsigned long long*)(__int64(piece) + nameAt) = params.name;
            const auto bits = (unsigned char*)(__int64(serverReady) + 0x70);
            *(unsigned char*)(__int64(piece) + *(int*)(__int64(serverReady) + 0x44) + bits[1]) |= bits[2];
        }
        if (stream) {
            unsigned char yes[16]{ 1 };
            processEvent(stream, setLoaded, yes);
            processEvent(stream, setVisible, yes);
        } else {
            unsigned char none[16]{};
            processEvent(piece, load, none);
        }
    }
}
// With Random chosen, the server picks the glider everyone sees and the player's own game picks another one.
// The "To Deploy" text reads the second, so this gives it the server's, just before the text is written.
inline BlueprintEvent runPrompt = nullptr;
inline void NameGlider(UObject* prompt) {
    static const int onController = PropertyAt(L"/Script/FortniteGame.FortPlayerControllerAthena:CustomizationLoadout");
    static const int onPawn = PropertyAt(L"/Script/FortniteGame.FortPlayerPawnAthena:CustomizationLoadout");
    static const int gliderAt = PropertyAt(L"/Script/FortniteGame.FortAthenaLoadout:Glider");
    static const int pawnAt = PropertyAt(L"/Script/Engine.Controller:Pawn");
    static const auto owner = FindObject<UFunction>(L"/Script/UMG.Widget:GetOwningPlayer");
    static const auto isChild = FindObject<UFunction>(L"/Script/Engine.KismetMathLibrary:ClassIsChildOf");
    static const auto math = FindObject<UObject>(L"/Script/Engine.Default__KismetMathLibrary");
    static const auto controllerClass = FindObject<UObject>(L"/Script/FortniteGame.FortPlayerControllerAthena");
    static const auto pawnClass = FindObject<UObject>(L"/Script/FortniteGame.FortPlayerPawnAthena");
    if (onController < 0 || onPawn < 0 || gliderAt < 0 || pawnAt < 0 || !owner || !isChild || !math || !controllerClass || !pawnClass) return;
    const auto is = [](UObject* object, UObject* kind) {
        struct { UObject* test; UObject* parent; bool yes; } params{ (UObject*)object->ClassPrivate, kind, false };
        processEvent(math, isChild, &params);
        return params.yes;
    };
    UObject* controller[2]{};
    processEvent(prompt, owner, controller);
    if (!controller[0] || !is(controller[0], controllerClass)) return;
    const auto pawn = *(UObject**)(__int64(controller[0]) + pawnAt);
    if (!pawn || !is(pawn, pawnClass)) return;
    const auto worn = *(UObject**)(__int64(pawn) + onPawn + gliderAt);
    if (worn) *(UObject**)(__int64(controller[0]) + onController + gliderAt) = worn;
}
inline void OnPromptTick(UObject* object, void* stack, void* result) {
    NameGlider(object);
    runPrompt(object, stack, result);
}
// The prompt loads with the match and leaves with it, like the lobby blueprints.
inline void FindGliderPrompt() {
    const auto tick = FindObject<UFunction>(L"/Game/Athena/HUD/AthenaAerialFeedback.AthenaAerialFeedback_C:Tick");
    if (!tick || !EventOf(tick) || EventOf(tick) == OnPromptTick) return;
    runPrompt = EventOf(tick);
    EventOf(tick) = OnPromptTick;
}

// 11.30: the film on the big screen was streamed by Epic while the event ran, so the game has no copy and the
// screen stays black. The screen can also play a file. This gives it the video the player chose, for as long as
// the event shows its film, and leaves the rest of the scene to the game.
inline std::wstring film;
inline UObject* screen = nullptr;
inline UObject* stream = nullptr;
inline ULONGLONG screenSince = 0, filmSince = 0;
inline bool filmDone = false;
inline BlueprintEvent runScreenShown = nullptr, runScreenGone = nullptr;

#define SCREEN L"/Game/Athena/BuildingActors/Props/Building/ActorBlueprints/Containers/Athena_Prop_Living_Television_Stream_Trigger.Athena_Prop_Living_Television_Stream_Trigger_C:"
#define PLAYER L"/Script/MediaAssets.MediaPlayer:"
inline void ReportFilm(const std::string& line) {
    static bool first = true;
    ReportTimed(L"client-film.log", first, line);
}
template <typename T> T* ScreenValue(const wchar_t* path) {
    const int at = PropertyAt(path);
    return at < 0 ? nullptr : (T*)(__int64(screen) + at);
}
inline long long AskPlayer(UObject* player, const wchar_t* question) {
    const auto function = FindObject<UFunction>(question);
    long long answer[4]{};
    if (player && function) processEvent(player, function, answer);
    return answer[0];
}
inline void CallScreen(const wchar_t* path) {
    const auto function = FindObject<UFunction>(path);
    unsigned char none[64]{};
    if (function) processEvent(screen, function, none);
}
inline void OnScreenShown(UObject* object, void* stack, void* result) {
    // Risky Reels has older screens of the same kind. Only the event's own one is wanted.
    const auto kind = FindObject<UObject>(L"/Game/Athena/Prototype/Blueprints/Galileo/Galileo_Prop_Living_Television_Stream_Trigger.Galileo_Prop_Living_Television_Stream_Trigger_C");
    if (kind && (UObject*)object->ClassPrivate == kind) {
        screen = object;
        screenSince = GetTickCount64();
        filmSince = 0;
        filmDone = false;
        // Without its stream, the screen waits instead of asking Epic for a film that no longer answers.
        const auto source = ScreenValue<UObject*>(SCREEN L"MediaSource");
        stream = source ? *source : nullptr;
        if (source) *source = nullptr;
        ReportFilm(std::format("big screen found, stream {}", stream != nullptr));
    }
    runScreenShown(object, stack, result);
}
inline void OnScreenGone(UObject* object, void* stack, void* result) {
    if (object == screen) {
        ReportFilm("big screen gone");
        const auto player = ScreenValue<UObject*>(SCREEN L"StreamingSyncTest");
        if (filmSince && !filmDone && player) AskPlayer(*player, PLAYER L"Close");
        screen = nullptr;
    }
    runScreenGone(object, stack, result);
}
inline void FindScreen() {
    const auto shown = FindObject<UFunction>(SCREEN L"ReceiveBeginPlay"), gone = FindObject<UFunction>(SCREEN L"ReceiveEndPlay");
    if (!shown || !gone || !EventOf(shown) || EventOf(shown) == OnScreenShown) return;
    screen = nullptr;
    runScreenShown = EventOf(shown);
    runScreenGone = EventOf(gone);
    EventOf(shown) = OnScreenShown;
    EventOf(gone) = OnScreenGone;
    ReportFilm("ready for the big screen");
}
inline void PlayFilm() {
    if (!screen || filmDone) return;
    const auto now = GetTickCount64();
    const auto player = ScreenValue<UObject*>(SCREEN L"StreamingSyncTest"), source = ScreenValue<UObject*>(SCREEN L"MediaSource"),
        fallback = ScreenValue<UObject*>(SCREEN L"FallbackMediaSource");
    const auto on = ScreenValue<bool>(SCREEN L"IsVideoTestEnabled"), local = ScreenValue<bool>(SCREEN L"VideoEnableLocalFallback"),
        loop = ScreenValue<bool>(SCREEN L"LoopVideo"), entered = ScreenValue<bool>(SCREEN L"EnteredStreamingZone");
    const auto tries = ScreenValue<int>(SCREEN L"VideoRetryCounter");
    if (!player || !*player || !source || !fallback || !on || !local || !loop || !entered || !tries) {
        ReportFilm("the big screen is not what was expected");
        filmDone = true;
        return;
    }
    if (!filmSince) {
        // The server says when the film starts. The screen only comes on for it, so do not wait for long.
        if (!*on && now - screenSince < 3000) return;
        const auto file = FindObject<UObject>(L"/Game/UITesting/StreamedVideo/event/FNBR_event_720.FNBR_event_720");
        const auto choose = FindObject<UFunction>(L"/Script/MediaAssets.FileMediaSource:SetFilePath");
        ReportFilm(std::format("starting the film, signal {}, file source {}", *on, file != nullptr));
        if (!file || !choose) { filmDone = true; return; }
        const int length = (int)film.size() + 1;
        struct { const wchar_t* text; int length, size; } path{ film.c_str(), length, length };
        processEvent(file, choose, &path);
        *fallback = file;
        *local = *on = true;
        *loop = false;
        *tries = 100;
        *source = stream;
        CallScreen(SCREEN L"AttemptOpenSource");
        *source = nullptr;
        filmSince = now;
        return;
    }
    static ULONGLONG reported = 0;
    const bool ready = (AskPlayer(*player, PLAYER L"IsReady") & 1) != 0, playing = (AskPlayer(*player, PLAYER L"IsPlaying") & 1) != 0;
    if (now - reported >= 2000) {
        reported = now;
        ReportFilm(std::format("{:>5} ms  ready {}  playing {}  error {}  at {:.1f} s", now - filmSince, ready, playing,
            (AskPlayer(*player, PLAYER L"HasError") & 1) != 0, AskPlayer(*player, PLAYER L"GetTime") / 10000000.0));
        if (*on && ready && !playing && now - filmSince > 1500) AskPlayer(*player, PLAYER L"Play");
    }
    // The film's part of the event lasts 70 seconds. A longer video ends with it.
    if (*on && now - filmSince < 71000) return;
    ReportFilm(std::format("film over after {} ms, by itself {}", now - filmSince, !*on));
    filmDone = true;
    *source = stream;
    *on = false;
    *entered = true;
    CallScreen(SCREEN L"CheckDistanceToScreen");
}
#undef SCREEN
#undef PLAYER
inline void CALLBACK FilmTimer(HWND, UINT, UINT_PTR, DWORD) {
    FindScreen();
    PlayFilm();
}

// 8.51: sending the players back to the island runs the same step of the event as bringing them to the vault. By
// then their game has unloaded the vault, so that step waits for it, five times a second, and nothing ends it. If
// the vault loads again later in the match, its sound starts. That sound mutes everything but the menus, and the
// sky goes black for a moment. Nobody enters the vault once the vote is over, so the step ends at once from then on.
#define SNOW L"/Game/Athena/Prototype/Blueprints/White/BP_SnowScripting.BP_SnowScripting_C:"
inline void ReportVault(const std::string& line) {
    static bool first = true;
    ReportTimed(L"client-vault.log", first, line);
}
inline void CALLBACK VaultTimer(HWND, UINT, UINT_PTR, DWORD) {
    static ULONGLONG next = 0;
    const auto now = GetTickCount64();
    if (now < next) return;
    next = now + 250;
    // The event's blueprint loads with the match and leaves with it.
    const auto event = FindObject<UObject>(L"/Game/Athena/Maps/Athena_POI_Foundations.Athena_POI_Foundations:PersistentLevel.BP_SnowScripting_2");
    const auto steps = event ? FindObject<UFunction>(SNOW L"ExecuteUbergraph_BP_SnowScripting") : nullptr;
    // The server sets this when the vote is over, and every player's game is told.
    const int over = steps ? PropertyAt(SNOW L"LoadOutroLevel") : -1;
    if (over < 0) return;

    // UStruct::Script in Unreal 4.22: the steps of the event, as the game has them in memory.
    const auto script = *(unsigned char**)(__int64(steps) + 0x58);
    const int length = *(int*)(__int64(steps) + 0x60);
    // Where the wait begins, where it goes back to its beginning, and three places that end a step.
    constexpr int begin = 7797, again = 8769, ends[]{ 8768, 8850, 8927 };
    constexpr unsigned char jump = 0x06, setArray = 0x31, endStep = 0x4D;
    static UFunction* known = nullptr;
    static bool reported = false;
    const bool expected = script && length > 35000 && length < 60000 && script[again] == jump && *(int*)(script + again + 1) == begin
        && script[ends[0]] == endStep && script[ends[1]] == endStep && script[ends[2]] == endStep
        && (script[begin] == setArray || script[begin] == endStep);
    if (known != steps) { known = steps; reported = false; }
    if (!reported) { reported = true; ReportVault(std::format("event found, steps as expected {}, length {}", expected, length)); }
    if (!expected) return;
    const bool late = *(bool*)(__int64(event) + over);
    const unsigned char wanted = late ? endStep : setArray;
    if (script[begin] == wanted) return;
    script[begin] = wanted;
    ReportVault(late ? "the vote is over, waiting for the vault is off" : "waiting for the vault is on");
}
#undef SNOW

// 10.40: when The End finished, Epic's servers sent every player back to the lobby, and the lobby showed only the
// black hole until Chapter 2. That lobby screen is in the game (FrontEnd_RockyRidge: the black hole, its sound and a
// hidden game). The game shows it instead of the lobby when the setting RockyRidgeMode is "NoBernieNo", which Epic
// sent from their servers at the end. This sets it in the player's game once the film has faded to black, and
// LiveNite's server then sends everyone to the lobby, as the event asks. The black hole itself, its camera and the
// film that carries on from the match are in the lobby level Frontend_Lobby_Background_1, which the calendar
// chooses (see LiveNiteTheEnd.h). As in 2019, the lobby then stays on the black hole until the game is closed.
constexpr double FilmBlack = 271.3;
constexpr ULONGLONG LobbyWait = 60000; // How long the lobby may take to appear.
inline void ReportEnd(const std::string& line) {
    static bool first = true;
    ReportTimed(L"client-theend.log", first, line);
}
// Calls a function of the game by its path. False if the game has no such function.
inline bool Run(UObject* object, const wchar_t* function, void* params) {
    const auto found = object ? FindObject<UFunction>(function) : nullptr;
    if (found) processEvent(object, found, params);
    return found != nullptr;
}
inline UObject* Library(const wchar_t* path) { return FindObject<UObject>(path); }
inline bool IsAlive(UObject* object) {
    struct { UObject* object; bool alive; } params{ object, false };
    return object && Run(Library(L"/Script/Engine.Default__KismetSystemLibrary"), L"/Script/Engine.KismetSystemLibrary:IsValid", &params) && params.alive;
}
// Where the film is, in seconds from its start. Less than 0 if it is not playing here.
inline double FilmSeconds(UObject* film) {
    UObject* player[2]{};
    if (!IsAlive(film) || !Run(film, L"/Script/LevelSequence.LevelSequenceActor:GetSequencePlayer", player) || !player[0]) return -1;
    struct Time { int frame; float part; int rate, per; } now[2]{}, start[2]{};
    Run(player[0], L"/Script/MovieScene.MovieSceneSequencePlayer:GetCurrentTime", now);
    Run(player[0], L"/Script/MovieScene.MovieSceneSequencePlayer:GetStartTime", start);
    const auto seconds = [](const Time& time) { return time.rate > 0 ? (time.frame + time.part) * time.per / time.rate : -1.0; };
    const double from = seconds(start[0]) > 0 ? seconds(start[0]) : 0;
    return seconds(now[0]) < 0 ? -1 : seconds(now[0]) - from;
}
// Sets Epic's setting the way their servers' settings file did, and reads it back.
inline bool ChooseBlackHoleLobby() {
    const auto options = FindObject<UObject>(L"/Script/FortniteGame.Default__FortRuntimeOptions");
    const int modeAt = PropertyAt(L"/Script/FortniteGame.FortRuntimeOptions:RockyRidgeMode");
    const auto text = Library(L"/Script/Engine.Default__KismetStringLibrary");
    if (!options || modeAt < 0 || !text) return false;
    static const wchar_t mode[] = L"NoBernieNo", property[] = L"RockyRidgeMode";
    struct { const wchar_t* text; int length, size; unsigned long long name; } name{ property, (int)std::size(property), (int)std::size(property) };
    Run(text, L"/Script/Engine.KismetStringLibrary:Conv_StringToName", &name);
    struct { UObject* object; unsigned long long name; const wchar_t* text; int length, size; } set{ options, name.name, mode, (int)std::size(mode), (int)std::size(mode) };
    Run(Library(L"/Script/Engine.Default__KismetSystemLibrary"), L"/Script/Engine.KismetSystemLibrary:SetStringPropertyByName", &set);
    const auto now = (const wchar_t**)(__int64(options) + modeAt);
    return *now && wcscmp(*now, mode) == 0;
}
// Whether the lobby put the black hole screen up, in the level that holds the black hole.
inline bool LobbyShowsBlackHole() {
    if (!FindObject<UObject>(L"/Game/Maps/Frontend_Lobby_Background_1.Frontend_Lobby_Background_1")) return false;
    const auto lobby = FindObject<UObject>(L"/Game/Maps/Frontend.Frontend");
    const auto screen = FindObject<UObject>(L"/Game/UI/Foundation/RockyRidge/FrontEnd_RockyRidge.FrontEnd_RockyRidge_C");
    if (!lobby || !screen) return false;
    struct { UObject* world; UObject** found; int count, size; UObject* kind; bool topOnly; } params{ lobby, nullptr, 0, 0, screen, false };
    Run(Library(L"/Script/UMG.Default__WidgetBlueprintLibrary"), L"/Script/UMG.WidgetBlueprintLibrary:GetAllWidgetsOfClass", &params);
    return params.count > 0;
}
inline void CALLBACK TheEndTimer(HWND, UINT, UINT_PTR, DWORD) {
    static ULONGLONG next = 0, chosenAt = 0, leftAt = 0;
    static bool lobbyReported = false;
    const auto now = GetTickCount64();
    if (now < next) return;
    next = now + 250;
    const auto match = FindObject<UObject>(L"/Game/Athena/Maps/Athena_Terrain.Athena_Terrain");
    if (!chosenAt) {
        if (!match) return;
        const double seconds = FilmSeconds(FindObject<UObject>(L"/Game/Athena/Maps/Test/S10/NightNightSequenceMap.NightNightSequenceMap:PersistentLevel.NightNight_3"));
        if (seconds < FilmBlack) return;
        chosenAt = now;
        ReportEnd(std::format("the film is black at {:.1f} s, the lobby will show the black hole {}", seconds, ChooseBlackHoleLobby()));
        return;
    }
    if (lobbyReported || match) return;
    if (!leftAt) leftAt = now;
    const bool shown = LobbyShowsBlackHole();
    if (!shown && now - leftAt < LobbyWait) return;
    lobbyReported = true;
    ReportEnd(std::format("back in the lobby, the lobby shows the black hole {}", shown));
}
// The game remembers the mode picked last in FortGameUserSettings.LastSelectedPlaylist and selects it in the
// lobby, if Epic's settings file (here, LiveNite's login server) lists it. Older games keep it as a name or a
// string, later ones as a struct that starts with the name. Each is checked before it is written, so an
// unexpected layout is left alone and only logged.
inline std::wstring hostPlaylist;
struct Name { int index, number; };
inline Name MakeName(const wchar_t* text) {
    struct { const wchar_t* text; int length, size; Name name; } params{ text, (int)wcslen(text) + 1, (int)wcslen(text) + 1, {} };
    Run(Library(L"/Script/Engine.Default__KismetStringLibrary"), L"/Script/Engine.KismetStringLibrary:Conv_StringToName", &params);
    return params.name;
}
inline std::wstring NameText(Name name) {
    struct { Name name; const wchar_t* text; int length, size; } params{ name, nullptr, 0, 0 };
    Run(Library(L"/Script/Engine.Default__KismetStringLibrary"), L"/Script/Engine.KismetStringLibrary:Conv_NameToString", &params);
    return params.text ? std::wstring(params.text) : L"";
}
inline bool Same(Name a, Name b) { return a.index == b.index && a.number == b.number; }
// A property of the object's class or its parents: its offset, and what kind of property it is.
inline void* FindField(UObject* object, Name name) {
    for (auto type = *(void**)(__int64(object) + 0x10); type; type = *(void**)(__int64(type) + Offsets::SuperStruct))
        for (auto field = *(void**)(__int64(type) + Offsets::Children); field; field = *(void**)(__int64(field) + Offsets::Next))
            if (Same(*(Name*)(__int64(field) + Offsets::PropName), name)) return field;
    return nullptr;
}
inline Name KindOf(void* field) {
    // From 4.25 a property is an FField, whose class holds its name first. Before, it is a UObject.
    return Engine_Version >= 425 ? **(Name**)(__int64(field) + 0x8) : *(Name*)(__int64(*(void**)(__int64(field) + 0x10)) + 0x18);
}
inline void ReportPlaylist(const std::string& line) {
    static bool first = true;
    ReportTimed(L"client-playlist.log", first, line);
}
inline void ChooseHostsPlaylist() {
    if (hostPlaylist.empty()) return;
    UObject* settings[1]{};
    if (!Run(Library(L"/Script/Engine.Default__GameUserSettings"), L"/Script/Engine.GameUserSettings:GetGameUserSettings", settings) || !settings[0]) return;
    const auto chosen = hostPlaylist;
    hostPlaylist.clear(); // Once: after this the player may pick another mode.
    const auto field = FindField(settings[0], MakeName(L"LastSelectedPlaylist"));
    if (!field) { ReportPlaylist("the game has no LastSelectedPlaylist"); return; }
    const auto at = __int64(settings[0]) + *(int*)(__int64(field) + Offsets::Offset_Internal);
    const auto kind = KindOf(field);
    const auto narrow = [](const std::wstring& text) { return std::string(text.begin(), text.end()); };
    if (Same(kind, MakeName(L"StrProperty"))) {
        struct { UObject* object; Name name; const wchar_t* text; int length, size; } set{ settings[0], MakeName(L"LastSelectedPlaylist"),
            chosen.c_str(), (int)chosen.size() + 1, (int)chosen.size() + 1 };
        Run(Library(L"/Script/Engine.Default__KismetSystemLibrary"), L"/Script/Engine.KismetSystemLibrary:SetStringPropertyByName", &set);
        ReportPlaylist("selected " + narrow(chosen) + " in the lobby, as text");
        return;
    }
    if (!Same(kind, MakeName(L"NameProperty")) && !Same(kind, MakeName(L"StructProperty"))) {
        ReportPlaylist("LastSelectedPlaylist is a " + narrow(NameText(kind)) + ", left alone");
        return;
    }
    // The playlist's name is the value itself, or among the first names of a struct. Older versions put the
    // kind of asset first (FortPlaylistAthena), then the name. It is a real name, or None if nothing was picked.
    std::wstring seen;
    const int names = Same(kind, MakeName(L"NameProperty")) ? 1 : 4;
    for (int i = 0; i < names; ++i) {
        auto& name = *(Name*)(at + i * sizeof(Name));
        const auto text = (unsigned)name.index < 0x1000000 && (unsigned)name.number < 0x10000 ? NameText(name) : L"?";
        seen += (i ? L", " : L"") + text;
        if (text == L"FortPlaylistAthena") continue;
        if (text != L"None" && text.rfind(L"Playlist_", 0) != 0) break;
        name = MakeName(chosen.c_str());
        ReportPlaylist("selected " + narrow(chosen) + " in the lobby, was " + narrow(text) + " (" + narrow(NameText(kind)) + ")");
        return;
    }
    ReportPlaylist("LastSelectedPlaylist holds no playlist name (" + narrow(NameText(kind)) + ": " + narrow(seen) + "), left alone");
}

inline void CALLBACK LobbyTimer(HWND, UINT, UINT_PTR, DWORD) {
    FindGliderPrompt();
    if (Fortnite_Version == 4.5) return; // Its lobby lights up by itself.
    if (Fortnite_Version == 6.21) { KeepDrifting(); CheckLake(); }
    FindLobbyEvents();
    if (!firstShown || relights >= (int)std::size(RelightTimes) || GetTickCount64() - firstShown < RelightTimes[relights]) return;
    ++relights;
    unsigned char none[256]{};
    processEvent(lobbyCamera, cameraShown, none);
}
inline bool WaitForGameWindow() {
    for (int i = 0; i < 1200 && !gameThread; ++i) {
        EnumWindows([](HWND window, LPARAM) -> BOOL {
            DWORD owner = 0;
            const DWORD thread = GetWindowThreadProcessId(window, &owner);
            wchar_t name[32]{};
            GetClassNameW(window, name, 32);
            if (owner != GetCurrentProcessId() || wcscmp(name, L"UnrealWindow") != 0) return TRUE;
            gameThread = thread;
            return FALSE;
        }, 0);
        if (!gameThread) Sleep(250);
    }
    return gameThread != 0;
}

// What this version needs on top of choosing the mode, if anything.
inline TIMERPROC versionTimer = nullptr;
inline void CALLBACK ClientTimer(HWND window, UINT message, UINT_PTR id, DWORD time) {
    ChooseHostsPlaylist();
    if (versionTimer) versionTimer(window, message, id, time);
}

// A timer runs on the thread that makes it, so this makes it from the game's own message loop.
inline LRESULT CALLBACK StartTimer(int code, WPARAM wParam, LPARAM lParam) {
    if (code >= 0 && !timer) timer = SetTimer(nullptr, 0, 50, ClientTimer);
    return CallNextHookEx(nullptr, code, wParam, lParam);
}

// Finds only the two engine functions this needs, by scanning code, and the layout of properties, which
// depends on the version alone. The server's full search also reads the game's objects, which do not exist
// yet when the window opens.
inline void StartClient() {
    Addresses::SetupVersion();
    Offsets::FindFields();
    wchar_t chosen[1024]{};
    if (GetEnvironmentVariableW(L"LIVENITE_PLAYLIST", chosen, 64) < 64) hostPlaylist = chosen;
    if (Fortnite_Version == 11.30) {
        if (GetEnvironmentVariableW(L"LIVENITE_FILM", chosen, (DWORD)std::size(chosen)) < std::size(chosen)) film = chosen;
        if (!film.empty()) { eventOffset = EventOffset424; versionTimer = FilmTimer; }
    }
    else if (Fortnite_Version == 8.51) { eventOffset = EventOffset424; versionTimer = VaultTimer; }
    else if (Fortnite_Version == 10.40) versionTimer = TheEndTimer; // Calls the game's functions only, so it needs no blueprint events.
    else if (Engine_Version == 421 || Fortnite_Version == 4.5) versionTimer = LobbyTimer;
    if (!versionTimer && hostPlaylist.empty()) return;
    processEvent = decltype(processEvent)(FindProcessEvent());
    StaticFindObjectOriginal = decltype(StaticFindObjectOriginal)(FindStaticFindObject());
    if (!processEvent || !StaticFindObjectOriginal) return;
    // Windows removes the hook when the thread that set it ends, so stay until the timer is running.
    const auto starter = SetWindowsHookExW(WH_GETMESSAGE, StartTimer, nullptr, gameThread);
    while (starter && !timer && PostThreadMessageW(gameThread, WM_NULL, 0, 0)) Sleep(100);
    if (starter) UnhookWindowsHookEx(starter);
}
// A dark lobby is better than a closed game, so a failed search ends here.
inline DWORD RunClient() {
    if (!WaitForGameWindow()) return 0;
    __try { StartClient(); }
    __except (EXCEPTION_EXECUTE_HANDLER) { }
    return 0;
}
}
