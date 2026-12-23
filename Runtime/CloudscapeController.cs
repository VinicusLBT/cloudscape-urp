using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Cloudscape.URP
{
    /// <summary>Standalone scene controller. Use one per scene with a main, base, perspective camera.</summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("Rendering/Cloudscape Controller")]
    public sealed class CloudscapeController : MonoBehaviour
    {
        public enum Quality { Low, Medium, High }
        [Header("Scene")]
        public Light directionalLight;
        public bool driveDirectionalLight = true;
        public bool volumetricClouds = true;
        public bool cloudShadows = true;
        public Quality quality = Quality.Low;
        [Header("Sky clock")]
        [Range(0f, 24f)] public float solarHour = 14.4f;
        [Min(0f)] public float dayLengthSeconds = 720f;
        public bool animateTime = true;
        [Header("Weather")]
        [Range(0,1)] public float cloudCover = .42f;
        [Range(0,1)] public float rain;
        [Range(0,1)] public float mist;
        [Range(0,1)] public float windStrength = .4f;
        public Vector2 windDirection = new Vector2(.8f,.6f);
        [Header("Sky appearance")]
        public Color zenith = new Color(.18f,.38f,.78f,1);
        public Color horizon = new Color(.68f,.8f,.93f,1);
        [Range(.2f,3f)] public float exposure = 1.15f;
        [Range(.02f,.5f)] public float fallbackSoftness = .22f;
        [Range(.1f,10f)] public float fallbackScale = 1.6f;

        public string Status => VolumetricCloudRenderer.Status;
        public bool VolumeActive => VolumetricCloudRenderer.Active;
        static CloudscapeController owner;
        Material previousSky, runtimeSky;
        Light lightInUse;
        Texture originalCookie;
        Quaternion originalRotation;
        Color originalColor;
        float originalIntensity, originalShadowStrength;
        UniversalAdditionalLightData lightData;
        Vector2 originalCookieSize, originalCookieOffset;
        float days;
        Vector2 travel;
        bool captured, droveLight;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetOwner() => owner = null;

        void OnEnable()
        {
            if (owner != null && owner != this)
            {
                Debug.LogWarning("Cloudscape: only one active controller is supported.", this);
                enabled = false;
                return;
            }
            owner = this;
            days = 0f;
            travel = Vector2.zero;
            var shader = Resources.Load<Shader>("CloudscapeSky");
            if (shader == null || !shader.isSupported)
            {
                Debug.LogWarning("Cloudscape: procedural sky shader is unavailable.", this);
                enabled = false;
                return;
            }
            previousSky = RenderSettings.skybox;
            runtimeSky = new Material(shader) { name = "Cloudscape (runtime)", hideFlags = HideFlags.DontSave };
            RenderSettings.skybox = runtimeSky;
            CaptureLight(directionalLight != null ? directionalLight : RenderSettings.sun);
        }

        void CaptureLight(Light candidate)
        {
            RestoreLight();
            if (candidate == null || candidate.type != LightType.Directional) return;
            lightInUse = candidate;
            originalCookie = candidate.cookie;
            originalRotation = candidate.transform.rotation;
            originalColor = candidate.color;
            originalIntensity = candidate.intensity;
            originalShadowStrength = candidate.shadowStrength;
            lightData = candidate.GetComponent<UniversalAdditionalLightData>();
            if (lightData != null)
            {
                originalCookieSize = lightData.lightCookieSize;
                originalCookieOffset = lightData.lightCookieOffset;
            }
            captured = true;
            droveLight = false;
        }

        void RestoreCookie()
        {
            if (!captured || lightInUse == null) return;
            if (VolumetricCloudRenderer.IsShadowCookie(lightInUse.cookie))
            {
                lightInUse.cookie = originalCookie;
                if (lightData != null)
                {
                    lightData.lightCookieSize = originalCookieSize;
                    lightData.lightCookieOffset = originalCookieOffset;
                }
            }
        }

        void RestoreLight()
        {
            if (captured && lightInUse != null)
            {
                RestoreCookie();
                if (droveLight)
                {
                    lightInUse.transform.rotation = originalRotation;
                    lightInUse.color = originalColor;
                    lightInUse.intensity = originalIntensity;
                    lightInUse.shadowStrength = originalShadowStrength;
                }
            }
            captured = false;
            lightInUse = null;
            lightData = null;
        }

        void LateUpdate()
        {
            if (owner != this || runtimeSky == null) return;
            var candidate = directionalLight != null ? directionalLight : RenderSettings.sun;
            if (candidate != lightInUse) CaptureLight(candidate);
            if (animateTime && dayLengthSeconds > 0f)
            {
                float advance = Time.deltaTime / dayLengthSeconds;
                days += advance;
                solarHour = Mathf.Repeat(solarHour + advance * 24f, 24f);
            }
            float cloud = Mathf.Clamp01(cloudCover);
            float wind = Mathf.Clamp01(windStrength);
            var direction = windDirection.sqrMagnitude > .0001f ? windDirection.normalized : Vector2.zero;
            travel += direction * (2.3f * wind * Time.deltaTime);
            var c = CelestialModel.Evaluate(solarHour, days, cloud);
            runtimeSky.SetColor("_Zenith", zenith);
            runtimeSky.SetColor("_Horizon", horizon);
            runtimeSky.SetFloat("_Exposure", exposure);
            runtimeSky.SetFloat("_Softness", fallbackSoftness);
            runtimeSky.SetFloat("_Scale", fallbackScale);
            runtimeSky.SetFloat("_Cover", cloud);
            Shader.SetGlobalVector("_CloudscapeSkyState", new Vector4(c.Warmth,cloud,c.Night,solarHour<12 ? 1:0));
            Shader.SetGlobalVector("_CloudscapeWind", new Vector4(direction.x,direction.y,travel.x,travel.y));
            Shader.SetGlobalVector("_CloudscapeSunDir", V(c.SunDir, CelestialModel.SunAngularRadiusRad));
            Shader.SetGlobalVector("_CloudscapeMoonDir", V(c.MoonDir,c.MoonPhase));
            Shader.SetGlobalVector("_CloudscapeMoonRight", V(c.MoonRight,CelestialModel.MoonAngularRadiusRad));
            Shader.SetGlobalVector("_CloudscapeMoonUp", V(c.MoonUp,c.Earthshine));
            Shader.SetGlobalVector("_CloudscapeSunTint", C(c.SunTransmittance,c.SiderealAngleRad));
            Shader.SetGlobalVector("_CloudscapeMoonTint", C(c.MoonTransmittance,c.DeepNight));
            if (driveDirectionalLight && lightInUse != null)
            {
                droveLight = true;
                var ray = c.PrimaryLightRay;
                lightInUse.transform.rotation = Quaternion.LookRotation(ray, Mathf.Abs(ray.y) > .99f ? Vector3.forward : Vector3.up);
                lightInUse.color = c.LightColor;
                lightInUse.intensity = c.LightIntensity;
                lightInUse.shadowStrength = c.ShadowStrength;
            }
            Shader.SetGlobalVector("_CloudscapeCelestial", lightInUse != null ? -lightInUse.transform.forward : c.SunDir);
            var camera = Camera.main;
            bool viableCamera = camera != null && !camera.orthographic && camera.transform.position.y < 1500f;
            VolumetricCloudRenderer.Update(new VolumetricCloudRenderer.Conditions
            {
                Enabled = volumetricClouds && viableCamera,
                Quality = (int)quality, Cloud = cloud, Rain = Mathf.Clamp01(rain), Mist = Mathf.Clamp01(mist),
                Warmth = c.Warmth, Night = c.Night, WindStrength = wind, WindDirection = direction, Light = lightInUse
            });
            if (!cloudShadows || !VolumetricCloudRenderer.ApplyShadowCookie(lightInUse, lightData)) RestoreCookie();
        }

        static Vector4 V(Vector3 v,float w) => new Vector4(v.x,v.y,v.z,w);
        static Vector4 C(Color c,float w) => new Vector4(c.r,c.g,c.b,w);

        void OnDisable()
        {
            if (owner != this) return;
            RestoreLight();
            VolumetricCloudRenderer.ReleaseResources();
            if (RenderSettings.skybox == runtimeSky) RenderSettings.skybox = previousSky;
            if (runtimeSky != null) CoreUtils.Destroy(runtimeSky);
            runtimeSky = null;
            owner = null;
        }
    }
}
