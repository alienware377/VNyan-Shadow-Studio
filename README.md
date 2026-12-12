# Shadow Studio for VNyan

**A soft shaded studio look for your [VNyan](https://suvidriel.itch.io/vnyan) avatar: a key light
that throws real shadows, a faint fill, two rim lights and a grey ambient, all turning with the
camera.**

Toon shaders such as Poiyomi 8 often ignore Unity's cast shadows completely. Shadow Studio lays
the key light's shadows over the finished picture, so arms shade the body, hair shades the face
and clothes shade the skin on any material. Turning it off puts VNyan's own lighting back exactly
as it was.

## Features

- **Key, fill and rim lights.** The key light is the only one that throws shadows. The rim lights
  are two spot lights, one each side of the avatar and a little behind, always aimed at the chest.
  Sliders move them out, back and up in metres.
- **Rim edge glow** (optional): a crisp bright outline on the edges facing the rim lights, on its
  own or together with the rim lights.
- **Shadows on every material**, with darkness and **softness** sliders. Softness blurs shadow
  edges without bleeding onto the background or between parts far apart.
- **Steady shadows:** a fixed shadow map size and placement, so edges don't crawl or flicker as
  you move.
- **Painted shadows:** paint shadow onto the avatar with the mouse where nothing throws one (under
  a strap, inside a fold). The paint sticks to the mesh as the avatar moves, has its own softness
  and is saved per avatar.
- **Per-part settings:** for each mesh, choose whether it throws shadows, how much shadow shows on
  it, and its own softness.
- **Groups of parts,** like the groups in Jiggle Physics and PhysBones. Edit the members one by
  one, or link them so an edit to one goes to all. Copy and paste settings between parts.
- **Presets:** save the whole look under a name and switch between looks.
- Undo and redo, and a "?" on every control explaining what it does.

Works with the Spout2 output, so OBS gets the shadows too.

## Requirements

- VNyan on Windows with third-party plugins allowed (**Settings > Misc > Allow Third Party
  Plugins**). Made with VNyan 1.7.1b.
- Shadows only show on opaque materials. Transparent materials are left as they are.
- A locked Poiyomi material has its shadow settings written into the shader. If shadows look
  weaker on locked parts than on unlocked ones, keep the shadow properties animated when you lock,
  or lower **Show on materials**.

## Install

1. Download **`VNyan-Shadow-Studio-v0.6.1.zip`** from
   [Releases](https://github.com/alienware377/VNyan-Shadow-Studio/releases) and unzip it.
2. Close VNyan (it locks its plugin files while it's open).
3. Double-click **`install.bat`**. It looks for VNyan by itself and asks you to confirm, or asks
   you to **open your VNyan folder** (the one with `VNyan.exe` inside it). It only asks for admin
   rights if that folder is write-protected.
4. Start VNyan, open the Plugins window and click **Shadow Studio**, then turn it **On**.

By hand: copy the `ShadowStudio` folder from the zip into `<your VNyan folder>\Items\Assemblies\`.

To uninstall, close VNyan and delete that `ShadowStudio` folder. Settings, presets and paint live
in `%USERPROFILE%\AppData\LocalLow\Suvidriel\VNyan\` (`ShadowStudio.json`,
`ShadowStudio_presets`, `ShadowStudio_paint`).

## Updates

The plugin looks for a newer release on GitHub at most every 6 hours and shows an **Update**
button that opens the release page. It never downloads or installs anything by itself.

## Building

```
python build.py "<your VNyan folder>" [--bundle] [--out <build folder>]
```

Compiles `ShadowStudio.dll` with the Roslyn compiler that ships with Unity 2022.3.22f1.
`--bundle` also builds `ShadowStudio.vnobj` (the overlay shader and the plugin prefab) in Unity
batch mode. Set `UNITY` to point at a different `Unity.exe`.

## License

MIT, see [LICENSE](LICENSE).
