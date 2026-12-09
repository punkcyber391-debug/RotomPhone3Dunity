# Model pipeline: game models to app models

Turns a folder of Pokémon models (one sub-folder per model, each with an `.fbx` and its `.png` textures) into the
`.glb` files and `index.json` that the app's 3D viewer (`src/PKForge.Model3D`, `src/PKForge.App/Pokemon3D`) loads.

## Use

1. Install [Node.js](https://nodejs.org) (version 18 or newer), then once:

   ```
   cd tools/ModelPipeline
   npm install
   ```

2. Convert (the input folder holds the `pm0001_00_Rig`, `pm0004_00_Rig`, … folders):

   ```
   node build-models.mjs "D:\Pokemon\Models"
   ```

   Output goes to `src/PKForge.App/Resources/Models3D` (or the folder you give as a second argument):
   one `pm0004_00.glb` per model, `index.json`, and `report.txt`.
   Add `--skip-existing` to resume an interrupted run.

3. Build the app as usual. Models in `Resources/Models3D` are packed into the app and used on screens that
   support them. With no models the app behaves exactly as before.

## Reading report.txt

It lists models that look incomplete, for example *no animations* or *no separate eye layer*. A model without
animations is never shown in 3D (the flat picture is used instead). Fix those by re-exporting them.

## Notes

* Folder names must look like `pm<4-digit number>_<2-digit form>…` (`pm0006_51_Rig` = Mega Charizard X).
* Models are converted at full quality; nothing is compressed or stripped.
* Shiny Pokémon keep the flat picture, because only the normal-colour textures exist.
* The converted files are **not committed** (see `.gitignore`): they are Nintendo / Game Freak assets.
