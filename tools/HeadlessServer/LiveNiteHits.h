#pragma once
class AActor;

// Set while the 8.51 vault is open, so that hits on its pillars can be counted as votes.
// Kept apart from LiveNiteVault.h: each source file that includes events.h gets its own copy of the current event.
namespace LiveNite { inline void (*onBuildingHit)(AActor* building, float damage) = nullptr; }
