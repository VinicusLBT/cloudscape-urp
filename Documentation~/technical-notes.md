# Technical overview

Cloudscape URP is a self-contained renderer with procedural noise generation, a density and lighting model, a volumetric rendering pipeline, and a procedural sky shader. `CloudscapeController` exposes the weather, lighting and camera integration for Unity URP projects.

## From nature to appearance

A 2D weather map defines local cloud coverage with separate base/top morphology. A vertical profile maps normalized altitude to density. Coarse 3D repeatable noise describes masses and cavities; finer Worley noise erodes edges, while curl noise and wind perturb the field. A cloud layer is sampled along camera rays at variable steps, accumulating optical transmittance and approximate scattered light. The sky shader uses a separate procedural fallback as well as solar/lunar directions and atmospheric color. This captures selected visual characteristics of real cloud aggregation and development without solving fluid or microphysical equations.

## Pipeline

1. Generate 128³ RGBA base noise and 32³ detail noise, a 128² curl field and 512² weather field on a worker thread.
2. Upload immutable repeatable textures; update wind, coverage, lighting, shape and layer parameters.
3. Trace the spherical layer (1,500–4,000 m above the reference ground, maximum 42 km) at a reduced pixel rate, with depth information when available.
4. Resolve sparse samples and previous-frame history at half resolution, then composite over the sky at full screen.
5. Optional 512² directional light cookie from the same density function, over a 6 km region.

The controller exposes Low, Medium and High quality presets that adjust ray-march sample counts. Optional diagnostic hooks support GPU timing and temporal sampling experiments.
