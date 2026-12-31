# Sigma Cartographer

**Map exporting tool for KSP 1.12.5**

Everything ends up in `GameData/Sigma/Cartographer/PluginData/<body>/`.

Existing files are never replaced. If a name is already taken, the new file gets a number: `Image.png`, `Image_01.png`, `Image_02.png` and so on. All tiles of a map get the same number.


## In the game

Press **Alt+F12** and choose **Sigma Cartographer**, at the bottom of the list.

- **Maps**: export maps as a single image, as tiles, or as Leaflet tiles
- **Render**: take a picture of a body as seen from space
- **Body info**: find the highest and lowest points, the average elevation and the water coverage
- **Settings**: options, and the jobs that were saved with *Save for later*

Choose as many bodies as you like under *Bodies*. Each of them gets its own export.

Exports run in the background. *Smooth*, *Normal* and *Fast* set how much of the computer they may use.


## Settings.cfg

`GameData/Sigma/Cartographer/Settings.cfg` holds the options and the saved jobs. All values are optional, the ones below are the defaults unless noted. The menu rewrites this file when it saves something, which removes comments.

```
SigmaCartographer
{
    autoRun = False       // run all jobs at the main menu, each time KSP starts
    useCores = True       // use several processor cores for bodies that allow it
    frameTime = 50        // milliseconds of each frame that an export may use

    Maps
    {
        body = Kerbin

        colorMap = True
        heightMap = False
        normalMap = False
        slopeMap = False
        oceanMap = False
        biomeMap = False
        satelliteMap = False        // the maps above with shaded relief
        satelliteHeight = False
        satelliteSlope = False
        satelliteBiome = False
        vertexHeightMap16 = False   // see below
        vertexHeightMap24 = False

        width = 2048                // the height is always half of this
        tile = 1024                 // use the same value as width for a single image
        leaflet = False             // save tiles as <column>/<row>.png
        bitDepth = 8                // or 16
        exportFolder = MyMaps       // none by default
        printTile = 3               // only export this tile, can be repeated
        printFrom = 8               // only export a range of tiles
        printTo = 15

        oceanFloor = True
        alpha = False               // transparent land, if oceanFloor is off
        oceanColor = 0.1,0.1,0.2    // the color of the body by default
        LAToffset = 0
        LONoffset = -90             // 0 for Leaflet, see below
        flipH = True                // False for Leaflet
        flipV = False
        normalStrength = 1
        slopeMin = 0.2,0.3,0.4
        slopeMax = 0.9,0.6,0.5

        AltitudeColor               // from the lowest (0) to the highest (1) point
        {
            0 = 0,0,0
            1 = 1,1,1
        }
    }

    Render
    {
        body = Kerbin
        texture = satelliteMap      // required, see below
        size = 2048
        name = MyRender             // none by default
        LAToffset = 0
        LONoffset = 0
        lightLAT = 0
        lightLON = 0
        backgroundColor = 0,0,0,0
        unlit = False
    }

    Info
    {
        body = Kerbin               // can be repeated, all bodies if there is none
        definition = 0.5            // degrees between samples
    }
}
```


The `texture` of a render can be:

- any of the maps above, such as `satelliteMap`
- a texture of the game: `INTERNAL/satelliteMap`, `INTERNAL/colorMap`, `INTERNAL/satelliteBiome` or `INTERNAL/biomeMap`
- a loaded texture: `FILEPATH/` followed by its name

A render also uses `width`, `oceanFloor` and the colors of a map. `_Color`, `_SpecColor` and `_Shininess` change the material.


## Position

By default, maps line up with the textures that the game loads: flipped horizontally, with a longitude offset of -90. The first column is at 90° east, and from there it goes west. A flip also moves the map by one pixel, because the game reads its textures from the edge of a pixel.

Maps with shaded relief are made to look at, so they keep west on the left and 0° in the middle.

If you change `flipH` or `LONoffset`, your values apply to all maps. Use `flipH = False` and `LONoffset = 0` to get west on the left everywhere. That is the default for Leaflet.

`printTile`, `printFrom` and `printTo` use the numbers in the names of the files.


## Normal maps

Normal maps are made to be saved as DXT5nm, which moves the red channel to alpha. That is the format of the game's own textures.

- **Red** is brighter where the ground faces the right side of the image. On flipped maps, that is the west of the body.
- **Green** is brighter where the ground faces north.
- **Blue** is white. There is no alpha channel.

Flat ground is 0.5 (128 with 8 bits) in red and green. On bodies with an ocean, everything below sea level is flat.


## Leaflet

Use `level` instead of `width` to export one zoom level:

```
Maps
{
    body = Kerbin
    level = 2
    tile = 1024
}
```

Level 0 is 2 x 1 tiles, and each level doubles both. The tiles are saved as `ColorMap/<level>/<column>/<row>.png`, which is `{z}/{x}/{y}.png` in Leaflet. To keep it that way, the folder gets the number if the tiles already exist: `ColorMap_01/<level>/<column>/<row>.png`.


## 16 and 24 bits

An image with 8 bits per channel only has 256 different heights. There are two ways to get more of them.

**`bitDepth = 16`** exports normal PNGs with 65536 steps per channel, for image editors and other tools. Height maps are grayscale, unless they use *AltitudeColor*. Biome maps always have 8 bits, because their colors have to match the biomes exactly.

**`vertexHeightMap16 = True`** and **`vertexHeightMap24 = True`** export height maps for the *VertexHeightMap16* and *VertexHeightMap24* of [Kopernicus Expansion](https://kopernicuswiki.org/Syntax/Expansion/VertexHeightMap16), with 65536 or 16777216 different heights:

- It's ready to use, and doesn't have to go through the converter of Kopernicus Expansion.
- It's always a single image of up to 16384 x 8192, made for the way the terrain system reads it. Offsets, flips and tiles only change the other maps.
- `Info.txt` contains the matching config. Move the image to the folder of your planet pack and change `map` to its new place.
- It contains the complete terrain, so it replaces all other mods that change the height.

The plugin blends between the pixels of the map, so details that are smaller than a pixel get lost. For those, the size of the map matters more than its bits. With 16 bits, the heights of Kerbin are already less than 20 cm apart.


## Building

Open `[Source]/SigmaCartographer/SigmaCartographer.sln` in Visual Studio and build *Release*. `KSPRoot` in the project file is the KSP install to build against. The plugin is copied there too.
