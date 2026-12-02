---
title: "Launcher-style home page: groundwork findings"
author: Unknown
date: 2026-12-01
branch: master
cost: { minutes: 13, tokens: 141797 }
---

## Decided
- Nothing decided yet: user wants a Collapse-style launcher home (big art, launch button, news column) with IllusionLaunchers features; the current home becomes "recommended" or fills the news column. Waiting on which extra features and why.

## Tried and ruled out
- Nothing ruled out yet.

## Watch out
- Game folders already exist: SettingsViewModel.KoikatsuGameFolder / KoikatsuSunshineGameFolder (Mods section, with mods/BepInEx sanity check). Reuse them; don't add a second game-path setting.
- No game-launch code exists anywhere (only PluginContext.OpenAsync uses Process.Start), so launching KK/Studio/VR and editing game setup must be built from scratch.
- KK and KKS are separate paths, so a launcher has to pick or show both.
- The repo root has a Low IL label (see memory); a launched game may inherit low integrity, so check that before relying on it.
