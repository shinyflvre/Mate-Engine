# [Mate Engine](https://github.com/shinyflvre/Mate-Engine) - Custom Dance Player

## Load a PMX avatar

Select the unpacked `.pmx` in the model picker. Keep its texture folders next to the file, with the original relative paths intact. Mate Engine builds a Unity Humanoid from the MMD skeleton and uses its regular animation controller. Standard humanoid models can use the same idle animations and Humanoid dance bundles as VRM avatars.

Most PMX materials convert to VRM/MToon. The importer maps the base texture, additive sphere map, outline and the shadow colour from the toon ramp. Without a ramp it uses an approximate shade. Materials that require a multiply sphere map, additional UVs for a sphere map or vertex colours use the dedicated PMX toon shader. External MME effects are unsupported.

Secondary motion uses the model's rigid bodies and joints in an isolated Unity physics scene. A separate adjustment helps skirt panels follow raised thighs on standard rigs. Results can differ from Bullet, and some outfits can still clip during extreme poses. Soft bodies and impulse morphs are unsupported. SDEF and QDEF weights use linear skinning.

## Play an unpacked VMD dance

In the Mods menu, choose the character motion file (`.vmd`). Mate Engine installs a local copy with matching music and facial motion from the same directory. To install manually, put one directory per song under `Mods` or `StreamingAssets/CustomDances`. For example, a folder named `Evening` could contain these files.

```text
Evening/
  motion.vmd
  facial.vmd
  music.ogg
```

The face file and music are optional. MP3, OGG Vorbis and WAV are supported. If a folder contains multiple dances, match names such as `Evening.vmd`, `Evening_facial.vmd` and `Evening.mp3`. For a single dance, the player also recognizes a single audio file in that folder. VMD camera, lighting and shadow tracks are ignored.

Choose the song in the usual dance player. The timeline and speed button work during playback. Motion is applied to PMX bones directly or retargeted to Humanoid VRM and .me avatars. For best results, use standard MMD bone and morph names. Custom rigs and unusual body proportions can need adjustments.

## Technical Documentation

For more detailed instructions, refer to [MateEngine-CustomDancePlayer](https://github.com/maoxig/MateEngine-CustomDancePlayer).

### Dance File Instructions

Download all converted dance files and a sample pre-packaged dance file here:  
https://drive.google.com/drive/folders/1YU7-Hz-O8-9B2E58mxQxexJTBTCT42jr?usp=sharing

Creating a dance file (.unity3d) is easy: In Unity, package a `.anim` animation file, a corresponding `.controller` file, and an `.mp3`/`.ogg`/`.wav` audio file into an AssetBundle.

#### Dance File Structure (.unity3d AssetBundle)
Each dance uses a `.unity3d` AssetBundle containing the following resources (consistent naming recommended):

| Resource Type       | File Naming Convention          | Description                                                                                                                                                                                                          |
| ------------------- | ------------------------------- | -------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Animator Controller | `[DanceName].controller`        | Simple single-state controller: Create an Animator Controller, drag the `[DanceName].anim` file into the controller window. Unity auto-generates a state, and the "Entry" transitions unconditionally to this state. |
| Audio File          | `[DanceName].wav`/`.mp3`/`.ogg` | Supports 3 common formats; duration must match animation length to avoid desynchronization.                                                                                                                          |
| Animation           | `[DanceName].anim`              | Contains dance animation data.                                                                                                                                                                                       |

#### Additional Notes

For MMD facial expressions in a Unity dance bundle, follow the naming convention below.

**Facial expressions**: Use standard Japanese MMD BlendShapes (e.g., `あいうえお`), controlled via animation curves on the model's `Body` (`SkinnedMeshRenderer`).

For MMD dance file creation, see: https://github.com/maoxig/VroidMMDTools
