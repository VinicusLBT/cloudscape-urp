# Compatibility and testing

## Tested configuration

| Component | Configuration |
| --- | --- |
| Unity Editor | 6000.3.26f1 |
| Universal Render Pipeline | 17.3.0 (Render Graph) |
| Graphics API | Direct3D 11 |
| GPU | AMD Radeon integrated graphics / Ryzen 5 5600G (Vega 7) |
| Capture resolution | 1280 × 720 |
| Cloud quality | Low (timelapse), High (sun-facing stills) |

The package compiled and rendered in an independent Unity Editor project. Both the volumetric renderer and its procedural sky fallback rendered successfully. The volumetric mode remained active across a full simulated 24-hour sky cycle. The still images demonstrate solar illumination and cloud-edge scattering.

## Media

The [gallery](../README.md#gallery) and [timelapse](media/cloudscape-timelapse.mp4) show actual renders from the package. The timelapse accelerates approximately 120 seconds of simulation into 22.67 seconds of playback; 453 source frames were recorded. The animated GIF is a compressed version of the same sequence.

## Scope

This test establishes the editor rendering path on the configuration above. Standalone player builds, other graphics APIs and platforms, and broad device compatibility have not been validated. No FPS benchmarks are published. See the [README](../README.md#compatibility-and-limitations) for camera and rendering constraints.
