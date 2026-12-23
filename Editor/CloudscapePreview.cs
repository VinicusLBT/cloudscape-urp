using Cloudscape.URP;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace Cloudscape.Editor
{
    public static class CloudscapePreview
    {
        [MenuItem("Cloudscape/Create Preview Scene")]
        static void Create()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
            ground.name = "Preview Ground";
            ground.transform.localScale = Vector3.one * 100f;
            var cameraObject = new GameObject("Main Camera");
            cameraObject.tag = "MainCamera";
            var camera = cameraObject.AddComponent<Camera>();
            cameraObject.AddComponent<UniversalAdditionalCameraData>();
            camera.clearFlags = CameraClearFlags.Skybox;
            camera.farClipPlane = 6000f;
            cameraObject.transform.SetPositionAndRotation(new Vector3(0, 5, -25), Quaternion.Euler(-12, 0, 0));
            var lightObject = new GameObject("Directional Light");
            var light = lightObject.AddComponent<Light>();
            light.type = LightType.Directional;
            lightObject.AddComponent<UniversalAdditionalLightData>();
            light.shadows = LightShadows.Soft;
            lightObject.transform.rotation = Quaternion.Euler(45, -35, 0);
            RenderSettings.sun = light;
            var obj = new GameObject("Cloudscape");
            var controller = obj.AddComponent<CloudscapeController>();
            controller.directionalLight = light;
            controller.animateTime = false;
            controller.quality = CloudscapeController.Quality.Low;
            controller.cloudCover = .42f;
            Selection.activeGameObject = obj;
            EditorSceneManager.MarkSceneDirty(obj.scene);
        }
    }
}
