# Cloudscape URP ☁️

**A procedural sky and real-time volumetric cloud system for Unity 6 URP.**

<p align="center">
  <img src="Documentation~/media/sunlit-clouds.jpg" alt="Procedural volumetric clouds with the sun shining through a gap" width="100%">
</p>

<p align="center"><em>Actual rendering from Cloudscape URP in an independent Unity scene.</em></p>

[Português](README.pt-BR.md) · [Installation](#installation) · [Technical notes](Documentation~/technical-notes.md) · [MIT License](LICENSE)

## 24 hours in 23 seconds

<p align="center">
  <img src="Documentation~/media/cloudscape-timelapse.gif" alt="Looping timelapse of a complete simulated day and night" width="640">
</p>

<p align="center"><a href="Documentation~/media/cloudscape-timelapse.mp4"><strong>Watch or download the MP4</strong></a></p>

## Gallery

| **Morning backlight** | **Daylight** |
| :---: | :---: |
| ![Sunlight filtering around clouds](Documentation~/media/backlit-sunrise.jpg) | ![Blue sky with volumetric cloud formations](Documentation~/media/daylight.jpg) |
| **Golden hour** | **Night** |
| ![Setting sun between clouds](Documentation~/media/golden-hour.jpg) | ![Volumetric clouds under the stars](Documentation~/media/night.jpg) |

<sub>Real Unity renders. The timelapse shows the complete day and night cycle; the stills show sunlight interacting with the cloud volumes.</sub>

## Clouds that form and evolve, rather than static scenery

**The defining feature of Cloudscape is the way it builds a cloudscape from a changing three-dimensional density field instead of placing individual cloud sprites or scrolling a flat cloud texture.** The design takes its cues from natural cloud morphology:

- **Formation and aggregation:** a weather field determines where clouds appear and how broadly they cover the sky. Coarse 3D noise shapes clustered cloud masses and gaps; altitude-dependent density profiles shape their bases and tops.
- **Organic silhouettes and evolution:** fine erosion details carve into each mass, while wind and turbulence carry and reshape the visible formations over time. The goal is a sky with irregular edges, soft lobes and varied cloud groupings rather than repeated, uniform silhouettes.
- **Light throughout the day:** the renderer samples density through the cloud layer to approximate light absorption and scattering. As the sun moves from dawn to dusk, the same formations respond to the changing light direction and sky color, with shadows derived from the cloud density itself.

Together, these choices create a visually evolving sky inspired by nature, not a physical simulation of cloud microphysics or fluid dynamics.

## Why I built it

Cloudscape started as the sky system for **FreengiWars**, an independent game that I am developing. I wanted clouds that feel like clouds in nature: irregular masses with soft, rounded edges, layers that accumulate and evolve, sunlight wrapping around the silhouettes, and a sky that changes with weather rather than a static background. I was happy with the visual results in the game and wanted to make the technology useful to other developers, especially smaller teams who cannot justify building a cloud renderer from scratch.

The visual direction was inspired by **Red Dead Redemption 2**, **Grand Theft Auto VI**, and especially **Death Stranding 2**. I looked at how real clouds form, group into larger formations and change with altitude, wind and lighting. This is an independent implementation for Unity; it does not contain code, assets or proprietary technology from those titles and is not affiliated with their studios.

## Features

- Procedural 3D base and erosion noise: Perlin–Worley / Worley, generated asynchronously on the CPU.
- A weather field controls spatial coverage and independently shapes cloud bases and tops; profiles evoke stratus, stratocumulus and cumulus.
- Ray marching through a curved atmospheric shell, with extinction, directional scattering and approximate multiple scattering.
- Wind transports the weather field and detail noise; turbulence and erosion create evolving, non-uniform silhouettes.
- Temporal reprojection: trace one pixel of each 4×4 block at half resolution per frame by default, then resolve and composite. Three sample-count presets are available.
- Cloud shadows use a directional-light cookie derived from the same density field.
- Procedural skybox with sun, moon, twilight and stars, driven by an astronomical approximation. A non-volumetric cloud layer is the fallback while volumetric noise is loading or the mode is disabled.

This is a graphics-oriented approximation of weather and cloud morphology, **not a thermodynamic simulation** of condensation, fluid dynamics or real-world meteorology. It is intended for ground views. The existing ray-shell renderer is not designed for flying through the cloud layer.

## Installation

1. In a Unity **6000.3** project using **URP 17.3.0**, enable Render Graph (disable Compatibility Mode). Set the main Camera to Perspective, Base, and Skybox background, tagged MainCamera.
2. In Window → Package Manager → + → Add package from disk, select this repository's `package.json`. If you use a clone, select that file from the clone.
3. Add an empty GameObject and add **Cloudscape Controller**. Assign an existing Directional Light. Enter Play Mode. The procedural fallback appears while the 3D textures are calculated.
4. Adjust coverage, rain, mist, wind, time of day and exposure on the controller. Start with Low; turn off Volumetric Clouds to use the fallback. Disable Cloud Shadows if the light already uses another cookie. The controller owns the sky and optionally the directional light only while active.
5. For a small test scene, use **Cloudscape → Create Preview Scene** in the Unity editor. Save it to your project if desired.

No FreengiWars assemblies or art assets are required. This package is C# + ShaderLab/HLSL only. It does not depend on paid plugins. If only the fallback renders, check the controller status, Render Graph, 3D texture support and camera configuration.

## Compatibility and limitations

Cloudscape URP has been tested in Unity **6000.3.26f1** with **URP 17.3.0**, Render Graph and Direct3D 11 on AMD Radeon integrated graphics. Both volumetric clouds and the procedural fallback rendered successfully in the Unity Editor.

- Designed for perspective ground-level cameras below the cloud layer; one active controller and one main camera.
- Reflection probes use the procedural fallback. Camera stacks, orthographic cameras, XR, mobile and other render pipelines are not supported or have not been validated.
- The sun and moon use an astronomical approximation with fixed initial parameters. Cloud illumination includes directional scattering and cloud-edge lighting, not separate atmospheric light shafts.

See [technical architecture](Documentation~/technical-notes.md) and [compatibility and testing](Documentation~/validation.md) for details.

## Technical references

The implementation's algorithmic lineage includes public research by Andrew Schneider and Guerrilla:

- [The Real-Time Volumetric Cloudscapes of Horizon Zero Dawn (2015)](https://www.guerrilla-games.com/read/the-real-time-volumetric-cloudscapes-of-horizon-zero-dawn)
- [Nubis: Authoring Real-Time Volumetric Cloudscapes with the Decima Engine (2017)](https://www.guerrilla-games.com/read/nubis-authoring-real-time-volumetric-cloudscapes-with-the-decima-engine)
- [Nubis, Evolved (2022)](https://www.guerrilla-games.com/read/nubis-evolved)

These technical papers and the visual game references are credited separately. The package is not official Nubis or Decima software.

## License and contributing

Cloudscape URP is licensed under the [MIT License](LICENSE), copyright © 2026 Vinicius Bittencourt. The license covers this standalone package, not the FreengiWars game or third-party software and assets. Contributions, reproducible bug reports and feedback from developers are welcome.
