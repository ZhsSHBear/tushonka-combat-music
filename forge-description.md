## Tushonka Combat Music

Dynamic combat music, the S.T.A.L.K.E.R. way. 🎵

Quiet raid? Silence. A fight breaks out? An energetic track kicks in. You run into cover while enemies are still hunting you? The music drops to a **muffled, tense rumble**, like it's playing behind a wall. They lose you? It slowly fades out.

---

### ✨ How it works

| State | When | Music |
|---|---|---|
| 🌲 **Calm** | nobody knows about you | silence |
| 🔥 **Combat** | an enemy sees you or shoots at you, or you get hit | full volume |
| 🫣 **Search** | after a fight you're in cover, enemies can't see you but are still looking | quiet and muffled |
| 🌫️ **Fade out** | nobody is looking for you anymore | smoothly fades away |

- Combat is detected from the **bots' own memory**: who they are targeting, whether they can see you, whether they're shooting at you. Plus any real hit you take (bullets, explosions, melee). Bleeding, falling and the like don't count.
- **Search only follows a fight.** The music never tells you that someone is sneaking up on you before any contact. No free wallhacks. 😉
- Tracks are shuffled and never repeat back to back.
- **No stutter:** tracks are kept compressed and loaded ahead of time (when the raid starts and while the current track plays), so the music starts instantly when the shooting does.

---

### 📦 Installation

1. Extract the archive into your **game folder** (the one with `EscapeFromTarkov.exe`).
2. **Add your music** (`.ogg`, `.mp3` or `.wav`) to:

```
BepInEx/plugins/TushonkaCombatMusic/music/combat/
```

3. Start the game.

**The mod comes without music,** so pick tracks you like: S.T.A.L.K.E.R. combat themes, your favourite metal, anything. `.m4a` files are not supported, convert them to `.mp3` first.

Client-side only, no server mod needed.

---

### ⚙️ Settings (F12 in game)

- **Volume**, **Volume while hiding (%)**, **Muffle while hiding**
- **Start when an enemy spots you:** on by default; turn it off to start only when shots are fired at you
- **Max enemy distance (m):** 250 by default
- **Keep combat music (seconds)** and **How long enemies search (seconds)**
- **Fade in / Fade out**
- **Show debug info:** shows the current state and the reason (for example, "Scav sees you") in the top left corner
- **Test states:** press **Ctrl+M** to cycle Combat → Search → Calm → automatic, even in the main menu

---

### ❓ Troubleshooting

- **No music at all.** Turn on **Show debug info** in F12 and check "tracks found". If it's 0, the tracks are in the wrong folder or in an unsupported format.
- **Music starts too often.** Turn off **Start when an enemy spots you**, or lower **Max enemy distance**.

---

### 🗑️ Uninstall

Delete the `BepInEx/plugins/TushonkaCombatMusic` folder.

---

Inspired by Bobby's Music Player (SPT 3.x). Written from scratch for SPT 4.1.

Also check out my other mods: **Escape From Tushonka: Live-style Launcher** and **Tushonka Jumpscare**.

> Fan-made mod, not affiliated with the developers of Escape from Tarkov or the SPT team.
