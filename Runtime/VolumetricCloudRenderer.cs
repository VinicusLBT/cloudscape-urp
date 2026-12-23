using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace Cloudscape.URP
{
    /// <summary>
    /// Renderizador de nuvens volumétricas inspirado nas técnicas públicas do Nubis da Guerrilla.
    /// Quando desativado, utiliza-se o céu procedural alternativo.
    /// Ligado: marcha de raios numa casca esférica (2015/2017), perfil vertical × cobertura (2022), iluminação
    /// Beer + Henyey-Greenstein duplo + espalhamento múltiplo aproximado + ambiente pelo perfil (2017/2022),
    /// 1/16 dos pixels da meia resolução por quadro com reprojeção (2015) e sombra no chão pelo mesmo campo
    /// (adaptação nossa). O CloudscapeController chama <see cref="Update"/> a cada quadro.
    /// </summary>
    public static class VolumetricCloudRenderer
    {
        public struct Conditions
        {
            public bool Enabled;
            public int Quality;
            public float Cloud, Rain, Mist, Warmth, Night, WindStrength;
            public Vector2 WindDirection;
            public Light Light;
        }

        // Camada de 1.500 a 4.000 m (2015). Raio menor que o da Terra para a base encostar no horizonte
        // a ~37 km, dentro do alcance da marcha (2015: "encolher o raio força a escala").
        const float PlanetRadius = 450000f, CloudBase = 1500f, CloudTop = 4000f, MaxDistance = 42000f;
        const float WeatherTile = 26000f, BaseNoiseTile = 7000f, DetailNoiseTile = 800f, CurlTile = 5200f;
        const float NoiseWrap = 99000f;
        const int ShadowResolution = 512;
        const float ShadowSize = 6000f;

        /// <summary>Medições: 0 = automático (bloco 4×4), 1 = sem reprojeção (todos os pixels da meia resolução), 2 = 2×2.</summary>
        public static int DebugBlock;

        public static readonly ProfilingSampler TraceSampler = new ProfilingSampler("FW Nubis: traçar");
        public static readonly ProfilingSampler ResolveSampler = new ProfilingSampler("FW Nubis: reprojetar");
        public static readonly ProfilingSampler CompositeSampler = new ProfilingSampler("FW Nubis: compor");
        public static readonly ProfilingSampler ShadowSampler = new ProfilingSampler("FW Nubis: sombra");

        /// <summary>Liga os gravadores de GPU das passadas (medições).</summary>
        public static void EnableTiming(bool enabled)
        {
            TraceSampler.enableRecording = ResolveSampler.enableRecording = enabled;
            CompositeSampler.enableRecording = ShadowSampler.enableRecording = enabled;
        }

        /// <summary>Tempo de GPU do último quadro (ms): traçar, reprojetar, compor e sombra.</summary>
        public static Vector4 GpuTimes => new Vector4(TraceSampler.gpuElapsedTime, ResolveSampler.gpuElapsedTime,
            CompositeSampler.gpuElapsedTime, ShadowSampler.gpuElapsedTime);

        static readonly int LayerId = Shader.PropertyToID("_CloudscapeVolumeLayer");
        static readonly int CoverId = Shader.PropertyToID("_CloudscapeVolumeCover");
        static readonly int ScalesId = Shader.PropertyToID("_CloudscapeVolumeScales");
        static readonly int WindId = Shader.PropertyToID("_CloudscapeVolumeWind");
        static readonly int ShapeId = Shader.PropertyToID("_CloudscapeVolumeShape");
        static readonly int HorizonId = Shader.PropertyToID("_CloudscapeVolumeHorizon");
        static readonly int LightId = Shader.PropertyToID("_CloudscapeVolumeLight");
        static readonly int PhaseId = Shader.PropertyToID("_CloudscapeVolumePhase");
        static readonly int CameraId = Shader.PropertyToID("_CloudscapeVolumeCamera");
        static readonly int MarchId = Shader.PropertyToID("_CloudscapeVolumeMarch");
        static readonly int WindDirId = Shader.PropertyToID("_CloudscapeVolumeWindDir");
        static readonly int SunColorId = Shader.PropertyToID("_CloudscapeVolumeSunColor");
        static readonly int AmbientColorId = Shader.PropertyToID("_CloudscapeVolumeAmbientColor");
        static readonly int CompositeId = Shader.PropertyToID("_CloudscapeVolumeComposite");
        static readonly int BaseNoiseId = Shader.PropertyToID("_CloudscapeVolumeBaseNoise");
        static readonly int DetailNoiseId = Shader.PropertyToID("_CloudscapeVolumeDetailNoise");
        static readonly int CurlId = Shader.PropertyToID("_CloudscapeVolumeCurl");
        static readonly int WeatherId = Shader.PropertyToID("_CloudscapeVolumeWeather");
        static readonly int ShadowOriginId = Shader.PropertyToID("_CloudscapeVolumeShadowOrigin");
        static readonly int ShadowRightId = Shader.PropertyToID("_CloudscapeVolumeShadowRight");
        static readonly int ShadowUpId = Shader.PropertyToID("_CloudscapeVolumeShadowUp");
        static readonly int ShadowFwdId = Shader.PropertyToID("_CloudscapeVolumeShadowFwd");
        static readonly int ShadowParamsId = Shader.PropertyToID("_CloudscapeVolumeShadowParams");
        static readonly int ShadowLookId = Shader.PropertyToID("_CloudscapeVolumeShadowLook");
        internal static readonly int SkyFlagId = Shader.PropertyToID("_CloudscapeNubisSky");

        static Material _material;
        static Texture3D _baseNoise, _detailNoise;
        static Texture2D _curl, _weather;
        static Task<NubisNoise.Data> _job;
        static bool _failed, _hooked;
        static RenderTexture _shadow;
        static CloudPass _pass;
        static SkyFlagPass _flagPass;
        static int _lastUpdate = -10;
        static Vector2 _weatherOffset, _noiseOffset;
        internal static Vector2 FrameMotion;

        public static bool Active { get; private set; }
        public static string Status { get; private set; } = "Desligado.";

        public static bool Supported =>
            SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null && SystemInfo.supports3DTextures &&
            GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset &&
            GraphicsSettings.GetRenderPipelineSettings<RenderGraphSettings>()?.enableRenderCompatibilityMode != true;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            ReleaseResources();
            Active = false;
            _failed = false;
            _job = null;
            _pass = null;
            _flagPass = null;
            _lastUpdate = -10;
            _weatherOffset = _noiseOffset = FrameMotion = Vector2.zero;
            Status = "Desligado.";
            Shader.SetGlobalFloat(SkyFlagId, 0f);
        }

        public static void Update(in Conditions c)
        {
            if (!c.Enabled || c.Light == null)
            {
                Deactivate("Disabled.");
                return;
            }
            if (!Supported)
            {
                Deactivate("Requer texturas 3D e URP com Render Graph.");
                return;
            }
            if (!EnsureResources())
            {
                Active = false;
                return;
            }

            float dt = Time.deltaTime;
            // Vento em altitude: mais rápido que no chão, mesma direção configurada no controlador.
            float speed = Mathf.Lerp(5f, 16f, c.WindStrength);
            FrameMotion = c.WindDirection * (speed * dt);
            _weatherOffset = Wrap(_weatherOffset - FrameMotion, WeatherTile);
            var side = new Vector2(-c.WindDirection.y, c.WindDirection.x);
            _noiseOffset = Wrap(_noiseOffset - c.WindDirection * (speed * 1.25f * dt) - side * (0.8f * dt), NoiseWrap);
            SetGlobals(c);
            _lastUpdate = Time.frameCount;
            Active = true;
            Status = "Nuvens volumétricas ativas.";
            Hook();
        }

        public static void Deactivate(string status = "Desligado.")
        {
            Status = status;
            if (!Active && !_hooked) return;
            Active = false;
            Unhook();
            Shader.SetGlobalFloat(SkyFlagId, 0f);
            _pass?.ReleaseHistory();
        }

        public static void ReleaseResources()
        {
            Deactivate();
            _pass?.ReleaseHistory();
            _pass = null; _flagPass = null;
            _job = null; _failed = false;
            CoreUtils.Destroy(_material); _material = null;
            CoreUtils.Destroy(_baseNoise); _baseNoise = null;
            CoreUtils.Destroy(_detailNoise); _detailNoise = null;
            CoreUtils.Destroy(_curl); _curl = null;
            CoreUtils.Destroy(_weather); _weather = null;
            if (_shadow != null) { _shadow.Release(); CoreUtils.Destroy(_shadow); _shadow = null; }
            Shader.SetGlobalFloat(SkyFlagId, 0f);
            _weatherOffset = _noiseOffset = FrameMotion = Vector2.zero;
        }

        static Vector2 Wrap(Vector2 v, float period) => new Vector2(Mathf.Repeat(v.x, period), Mathf.Repeat(v.y, period));

        static bool EnsureResources()
        {
            if (_failed) return false;
            if (_material == null)
            {
                var shader = Resources.Load<Shader>("CloudscapeVolume");
                if (shader == null || !shader.isSupported)
                {
                    _failed = true;
                    Status = "Shader das nuvens volumétricas indisponível nesta placa.";
                    return false;
                }
                _material = CoreUtils.CreateEngineMaterial(shader);
            }
            if (_baseNoise != null) return true;

            _job ??= NubisNoise.GenerateAsync(20261216);
            if (!_job.IsCompleted)
            {
                Status = "Gerando ruídos das nuvens...";
                return false;
            }
            if (_job.IsFaulted)
            {
                _failed = true;
                Status = "Falha ao gerar os ruídos das nuvens.";
                Debug.LogException(_job.Exception);
                return false;
            }
            var data = _job.Result;
            _job = null;
            _baseNoise = Volume(data.BaseMips, NubisNoise.BaseSize, "Nubis: ruído base 128³");
            _detailNoise = Volume(data.DetailMips, NubisNoise.DetailSize, "Nubis: ruído de detalhe 32³");
            _curl = Flat(data.Curl, NubisNoise.CurlSize, "Nubis: rotacional", false);
            _weather = Flat(data.Weather, NubisNoise.WeatherSize, "Nubis: mapa de nuvens", true);
            Shader.SetGlobalTexture(BaseNoiseId, _baseNoise);
            Shader.SetGlobalTexture(DetailNoiseId, _detailNoise);
            Shader.SetGlobalTexture(CurlId, _curl);
            Shader.SetGlobalTexture(WeatherId, _weather);
            return true;
        }

        static Texture3D Volume(Color32[][] mips, int size, string name)
        {
            var texture = new Texture3D(size, size, size, GraphicsFormat.R8G8B8A8_UNorm, TextureCreationFlags.MipChain, mips.Length)
            {
                name = name, wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear
            };
            for (int m = 0; m < mips.Length; m++) texture.SetPixelData(mips[m], m);
            texture.Apply(false, true);
            return texture;
        }

        static Texture2D Flat(Color32[] pixels, int size, string name, bool mips)
        {
            var texture = new Texture2D(size, size, GraphicsFormat.R8G8B8A8_UNorm,
                mips ? TextureCreationFlags.MipChain : TextureCreationFlags.None)
            {
                name = name, wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Bilinear
            };
            texture.SetPixelData(pixels, 0);
            texture.Apply(mips, true);
            return texture;
        }

        static void SetGlobals(in Conditions c)
        {
            float cloud = c.Cloud;
            // Clima configurado → mapa de nuvens: limpo = cúmulos esparsos; nublado = estratocúmulos contínuos;
            // chuva = mais altos, densos e escuros (2015: absorção maior nas nuvens de chuva); névoa = estratos baixos.
            float coverage = Mathf.Lerp(0.36f, 0.96f, Mathf.SmoothStep(0.1f, 1f, cloud));
            float connected = Mathf.SmoothStep(0.45f, 0.9f, cloud);
            float typeBias = Mathf.Lerp(0.12f, -0.18f, Mathf.SmoothStep(0.3f, 0.9f, cloud)) + c.Rain * 0.55f - c.Mist * 0.35f;
            Shader.SetGlobalVector(LayerId, new Vector4(PlanetRadius, CloudBase, CloudTop, MaxDistance));
            Shader.SetGlobalVector(CoverId, new Vector4(coverage, connected, typeBias, c.Rain));
            Shader.SetGlobalVector(ScalesId, new Vector4(1f / WeatherTile, 1f / BaseNoiseTile, 1f / DetailNoiseTile, 1f / CurlTile));
            Shader.SetGlobalVector(WindId, new Vector4(_weatherOffset.x, _weatherOffset.y, _noiseOffset.x, _noiseOffset.y));
            Shader.SetGlobalVector(ShapeId, new Vector4(0.52f, 145f, 0.017f * (1f + c.Rain * .85f), 450f));
            // 2015: de 15 a 35 km o céu vira cúmulos com ~50% de cobertura.
            Shader.SetGlobalVector(HorizonId, new Vector4(15000f, 35000f, Mathf.Max(0.5f, coverage * 0.92f), 1f - connected * 0.55f));
            var toLight = -c.Light.transform.forward;
            Shader.SetGlobalVector(LightId, new Vector4(toLight.x, toLight.y, toLight.z, 60f));
            // 2017: excentricidade 0,6 e um segundo lóbulo 0,99 - abertura para o contorno prateado.
            Shader.SetGlobalVector(PhaseId, new Vector4(0.6f, 0.85f, 0.1f, 0.6f));
            Shader.SetGlobalVector(WindDirId, c.WindDirection);
            // 2017: 54 passos olhando para cima e 96 no horizonte.
            Shader.SetGlobalVector(MarchId, Mathf.Clamp(c.Quality, 0, 2) switch
            {
                0 => new Vector4(32f, 56f, 96f, 3f / 20000f),
                1 => new Vector4(42f, 74f, 128f, 3f / 20000f),
                _ => new Vector4(54f, 96f, 160f, 3f / 20000f)
            });
            var cam = Camera.main;
            if (cam != null)
            {
                var p = cam.transform.position;
                Shader.SetGlobalVector(CameraId, new Vector4(p.x, p.y, p.z, 0f));
            }

            var sky = RenderSettings.skybox;
            float exposure = sky != null && sky.HasProperty("_Exposure") ? sky.GetFloat("_Exposure") : 1.15f;
            var sun = c.Light.color.linear * c.Light.intensity;
            Shader.SetGlobalVector(SunColorId, new Vector4(sun.r, sun.g, sun.b, 1f));
            // Adaptação: parte da luz do sol volta do chão e do próprio campo de nuvens para a base.
            var ambient = SkyAmbient(c, sky) + sun * 0.095f;
            Shader.SetGlobalVector(AmbientColorId, new Vector4(ambient.r, ambient.g, ambient.b, 1f));
            float haze = Mathf.Lerp(70000f, 14000f, Mathf.Max(c.Mist, c.Rain * 0.7f));
            Shader.SetGlobalVector(CompositeId, new Vector4(exposure * 0.9f, haze, 0f, 0f));
        }

        // Cor média do céu que ilumina as nuvens, com as mesmas cores do FWCeuDinamico (horizonte, zênite,
        // calor do fim de tarde, noite e nebulosidade). Adaptação nossa: o Nubis usa a atmosfera do Decima.
        static Color SkyAmbient(in Conditions c, Material sky)
        {
            Color zenith0 = sky != null && sky.HasProperty("_Zenith") ? sky.GetColor("_Zenith").linear : new Color(0.18f, 0.38f, 0.78f).linear;
            Color horizon0 = sky != null && sky.HasProperty("_Horizon") ? sky.GetColor("_Horizon").linear : new Color(0.68f, 0.8f, 0.93f).linear;
            float warmth = c.Warmth, night = c.Night;
            var sunset = new Color(1.46f, 0.45f, 0.17f);
            var horizon = Color.Lerp(horizon0, sunset * 0.76f + new Color(0.18f, 0.12f, 0.14f), warmth * 0.85f);
            horizon = Color.Lerp(horizon, new Color(0.11f, 0.16f, 0.30f), Mathf.SmoothStep(0.25f, 0.85f, night));
            horizon = Color.Lerp(horizon, new Color(0.032f, 0.048f, 0.095f), night * night);
            var zenith = Color.Lerp(zenith0, new Color(0.075f, 0.125f, 0.30f), warmth * 0.85f);
            zenith = Color.Lerp(zenith, new Color(0.002f, 0.005f, 0.018f), night);
            var average = Color.Lerp(horizon, zenith, 0.45f);
            var overcast = Color.Lerp(new Color(0.28f, 0.33f, 0.40f), new Color(0.018f, 0.028f, 0.052f), night);
            return Color.Lerp(average, overcast, c.Cloud * 0.76f) * 1.25f;
        }

        // ---------- sombra das nuvens no chão (cookie do sol) ----------

        public static bool IsShadowCookie(Texture texture) => texture != null && texture == _shadow;

        /// <summary>Troca o cookie de ruído do sol por um mapa feito do mesmo campo de nuvens que aparece no céu.</summary>
        public static bool ApplyShadowCookie(Light sun, UniversalAdditionalLightData data)
        {
            if (!Active || _material == null || sun == null || data == null) return false;
            var cam = Camera.main;
            if (cam == null) return false;
            if (_shadow == null)
            {
                _shadow = new RenderTexture(ShadowResolution, ShadowResolution, GraphicsFormat.R8G8B8A8_UNorm, GraphicsFormat.None)
                {
                    name = "Nubis: sombra das nuvens", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear
                };
                _shadow.Create();
            }
            var t = sun.transform;
            float texel = ShadowSize / ShadowResolution;
            var local = t.InverseTransformPoint(cam.transform.position);
            var center = new Vector2(Mathf.Round(local.x / texel) * texel, Mathf.Round(local.y / texel) * texel);
            data.lightCookieSize = new Vector2(ShadowSize, ShadowSize);
            data.lightCookieOffset = center;
            if (sun.cookie != _shadow) sun.cookie = _shadow;

            var cmd = CommandBufferPool.Get();
            using (new ProfilingScope(cmd, ShadowSampler))
            {
                var p = t.position;
                cmd.SetGlobalVector(ShadowOriginId, new Vector4(p.x, p.y, p.z, 0f));
                cmd.SetGlobalVector(ShadowRightId, t.right);
                cmd.SetGlobalVector(ShadowUpId, t.up);
                cmd.SetGlobalVector(ShadowFwdId, t.forward);
                cmd.SetGlobalVector(ShadowParamsId, new Vector4(center.x, center.y, ShadowSize, 0f));
                cmd.SetGlobalVector(ShadowLookId, new Vector4(0.3f, 0.9f, 0f, 0f));
                cmd.SetRenderTarget(_shadow);
                cmd.DrawProcedural(Matrix4x4.identity, _material, 3, MeshTopology.Triangles, 3, 1);
            }
            Graphics.ExecuteCommandBuffer(cmd);
            CommandBufferPool.Release(cmd);
            return true;
        }

        // ---------- passadas da câmera ----------

        static void Hook()
        {
            if (_hooked) return;
            _hooked = true;
            RenderPipelineManager.beginCameraRendering += BeginCamera;
            RenderPipelineManager.endCameraRendering += EndCamera;
        }

        static void Unhook()
        {
            if (!_hooked) return;
            _hooked = false;
            RenderPipelineManager.beginCameraRendering -= BeginCamera;
            RenderPipelineManager.endCameraRendering -= EndCamera;
        }

        static void EndCamera(ScriptableRenderContext context, Camera camera)
        {
            if (camera == Camera.main) Shader.SetGlobalFloat(SkyFlagId, 0f);
        }

        static void BeginCamera(ScriptableRenderContext context, Camera camera)
        {
            if (!Active || camera.cameraType != CameraType.Game || camera != Camera.main) return;
            if (_lastUpdate < Time.frameCount - 2)
            {
                Deactivate("Sem atmosfera ativa.");
                return;
            }
            // Quadro repetido da interpolação ou câmera que não desenha o céu.
            if (camera.cullingMask == 0 || camera.clearFlags != CameraClearFlags.Skybox) return;
            if (!camera.TryGetComponent<UniversalAdditionalCameraData>(out var data) ||
                data.renderType != CameraRenderType.Base || data.scriptableRenderer is not UniversalRenderer)
                return;
            _pass ??= new CloudPass(_material);
            _flagPass ??= new SkyFlagPass();
            _pass.Prepare(camera);
            data.scriptableRenderer.EnqueuePass(_flagPass);
            data.scriptableRenderer.EnqueuePass(_pass);
        }

        /// <summary>Desliga as nuvens 2D do céu só durante a câmera principal; a sonda de reflexo continua com elas.</summary>
        sealed class SkyFlagPass : ScriptableRenderPass
        {
            public SkyFlagPass() => renderPassEvent = RenderPassEvent.BeforeRenderingOpaques;

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
            {
                if (frameData.Get<UniversalResourceData>().isActiveTargetBackBuffer) return;
                using var builder = graph.AddUnsafePass<FlagData>("FW Nubis: céu sem nuvens 2D", out _);
                builder.AllowPassCulling(false);
                builder.AllowGlobalStateModification(true);
                builder.SetRenderFunc(static (FlagData _, UnsafeGraphContext context) => context.cmd.SetGlobalFloat(SkyFlagId, 1f));
            }

            sealed class FlagData { }
        }

        sealed class CloudPass : ScriptableRenderPass
        {
            static readonly int TraceId = Shader.PropertyToID("_CloudscapeVolumeTrace");
            static readonly int JitterId = Shader.PropertyToID("_CloudscapeVolumeJitter");
            static readonly int HistorySizeId = Shader.PropertyToID("_CloudscapeVolumeHistorySize");
            static readonly int InvViewProjId = Shader.PropertyToID("_CloudscapeVolumeInvViewProj");
            static readonly int PrevViewProjId = Shader.PropertyToID("_CloudscapeVolumePrevViewProj");
            static readonly int PrevCameraId = Shader.PropertyToID("_CloudscapeVolumePrevCamera");
            static readonly int MotionId = Shader.PropertyToID("_CloudscapeVolumeMotion");
            static readonly int TraceTexId = Shader.PropertyToID("_CloudscapeVolumeTraceTex");
            static readonly int HistoryTexId = Shader.PropertyToID("_CloudscapeVolumeHistoryTex");
            static readonly int ResolvedTexId = Shader.PropertyToID("_CloudscapeVolumeResolvedTex");
            static readonly int DepthTexId = Shader.PropertyToID("_CloudscapeVolumeDepthTex");
            // Ordem de Bayer: cada pixel do bloco é refeito uma vez a cada 16 quadros, bem espalhado (2015).
            static readonly int[] Bayer4 = { 0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5 };
            static readonly int[] Bayer2 = { 0, 2, 3, 1 };

            readonly Material _material;
            readonly MaterialPropertyBlock _properties = new MaterialPropertyBlock();
            readonly RTHandle[] _history = new RTHandle[2];
            int _current, _block, _sequence;
            bool _historyValid;
            Camera _camera;
            int _preparedFrame = -10, _recordedFrame = -10;
            Matrix4x4 _viewProj, _prevViewProj, _invViewProj;
            Vector3 _position, _prevPosition;
            Vector2 _motion;

            public CloudPass(Material material)
            {
                _material = material;
                renderPassEvent = RenderPassEvent.BeforeRenderingTransparents;
                requiresIntermediateTexture = true;
                ConfigureInput(ScriptableRenderPassInput.Depth);
            }

            public void Prepare(Camera camera)
            {
                if (camera == _camera && _preparedFrame == Time.frameCount) return;
                var view = camera.worldToCameraMatrix;
                view.SetColumn(3, new Vector4(0f, 0f, 0f, 1f));
                var viewProj = camera.projectionMatrix * view;
                var position = camera.transform.position;
                bool reset = camera != _camera || _preparedFrame != Time.frameCount - 1 ||
                             (position - _position).sqrMagnitude > 400f * 400f;
                _prevViewProj = reset ? viewProj : _viewProj;
                _prevPosition = reset ? position : _position;
                _motion = reset ? Vector2.zero : FrameMotion;
                _viewProj = viewProj;
                _invViewProj = viewProj.inverse;
                _position = position;
                if (reset) _historyValid = false;
                _camera = camera;
                _preparedFrame = Time.frameCount;
                _sequence++;
            }

            bool EnsureHistory(int width, int height)
            {
                var rt = _history[0]?.rt;
                if (rt != null && rt.width == width && rt.height == height) return false;
                ReleaseHistory();
                var descriptor = new RenderTextureDescriptor(width, height, GraphicsFormat.R16G16B16A16_SFloat, GraphicsFormat.None) { msaaSamples = 1 };
                _history[0] = RTHandles.Alloc(descriptor, FilterMode.Point, TextureWrapMode.Clamp, name: "FW Nubis: histórico A");
                _history[1] = RTHandles.Alloc(descriptor, FilterMode.Point, TextureWrapMode.Clamp, name: "FW Nubis: histórico B");
                return true;
            }

            public void ReleaseHistory()
            {
                _history[0]?.Release();
                _history[1]?.Release();
                _history[0] = _history[1] = null;
                _historyValid = false;
            }

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
            {
                var cameraData = frameData.Get<UniversalCameraData>();
                if (cameraData.camera != _camera) return;
                var resources = frameData.Get<UniversalResourceData>();
                if (resources.isActiveTargetBackBuffer) return;

                var target = cameraData.cameraTargetDescriptor;
                int block = DebugBlock is 1 or 2 ? DebugBlock : 4;
                int halfWidth = Mathf.Max(1, (target.width + 1) / 2), halfHeight = Mathf.Max(1, (target.height + 1) / 2);
                int traceWidth = (halfWidth + block - 1) / block, traceHeight = (halfHeight + block - 1) / block;
                int width = traceWidth * block, height = traceHeight * block;
                if (EnsureHistory(width, height) || block != _block) _historyValid = false;
                _block = block;

                var depth = resources.cameraDepthTexture;
                bool hasDepth = depth.IsValid();
                bool advance = _recordedFrame != Time.frameCount;
                int index = _sequence % (block * block);
                int order = block == 4 ? System.Array.IndexOf(Bayer4, index) : block == 2 ? System.Array.IndexOf(Bayer2, index) : 0;
                var sub = new Vector2(order % block, order / block);

                var setup = new PassData
                {
                    Owner = this,
                    Trace = new Vector4(traceWidth, traceHeight, block, _sequence),
                    Jitter = new Vector4(sub.x, sub.y, _historyValid ? 1f : 0f, hasDepth ? 1f : 0f),
                    HistorySize = new Vector4(width, height, 1f / width, 1f / height),
                    InvViewProj = _invViewProj,
                    PrevViewProj = _prevViewProj,
                    Camera = _position,
                    PrevCamera = _prevPosition,
                    Motion = _motion
                };

                var history = graph.ImportTexture(_history[_current]);
                var resolved = history;
                if (advance)
                {
                    var trace = graph.CreateTexture(new TextureDesc(traceWidth, traceHeight)
                    {
                        format = GraphicsFormat.R16G16B16A16_SFloat, name = "FW Nubis: traçado", filterMode = FilterMode.Point
                    });
                    using (var builder = graph.AddRasterRenderPass<PassData>("FW Nubis traçado", out var data, TraceSampler))
                    {
                        data.CopyFrom(setup, 0);
                        data.Depth = depth;
                        if (hasDepth) builder.UseTexture(depth);
                        builder.SetRenderAttachment(trace, 0, AccessFlags.WriteAll);
                        builder.AllowPassCulling(false);
                        builder.SetRenderFunc(static (PassData d, RasterGraphContext context) => d.Owner.Draw(d, context));
                    }

                    int next = 1 - _current;
                    var written = graph.ImportTexture(_history[next]);
                    using (var builder = graph.AddRasterRenderPass<PassData>("FW Nubis reprojeção", out var data, ResolveSampler))
                    {
                        data.CopyFrom(setup, 1);
                        data.TraceTexture = trace;
                        data.History = history;
                        builder.UseTexture(trace);
                        builder.UseTexture(history);
                        builder.SetRenderAttachment(written, 0, AccessFlags.WriteAll);
                        builder.AllowPassCulling(false);
                        builder.SetRenderFunc(static (PassData d, RasterGraphContext context) => d.Owner.Draw(d, context));
                    }
                    resolved = written;
                    _current = next;
                    _historyValid = true;
                    _recordedFrame = Time.frameCount;
                }

                using (var builder = graph.AddRasterRenderPass<PassData>("FW Nubis composição", out var data, CompositeSampler))
                {
                    data.CopyFrom(setup, 2);
                    data.Resolved = resolved;
                    builder.UseTexture(resolved);
                    builder.SetRenderAttachment(resources.activeColorTexture, 0, AccessFlags.ReadWrite);
                    builder.SetRenderAttachmentDepth(resources.activeDepthTexture, AccessFlags.Read);
                    builder.AllowPassCulling(false);
                    builder.AllowGlobalStateModification(true);
                    builder.SetRenderFunc(static (PassData d, RasterGraphContext context) => d.Owner.Draw(d, context));
                }
            }

            void Draw(PassData d, RasterGraphContext context)
            {
                _properties.Clear();
                _properties.SetVector(TraceId, d.Trace);
                _properties.SetVector(JitterId, d.Jitter);
                _properties.SetVector(HistorySizeId, d.HistorySize);
                _properties.SetMatrix(InvViewProjId, d.InvViewProj);
                _properties.SetMatrix(PrevViewProjId, d.PrevViewProj);
                _properties.SetVector(CameraId, new Vector4(d.Camera.x, d.Camera.y, d.Camera.z, 0f));
                _properties.SetVector(PrevCameraId, new Vector4(d.PrevCamera.x, d.PrevCamera.y, d.PrevCamera.z, 0f));
                _properties.SetVector(MotionId, new Vector4(d.Motion.x, d.Motion.y, 0f, 0f));
                switch (d.ShaderPass)
                {
                    case 0:
                        if (d.Jitter.w > 0.5f) _properties.SetTexture(DepthTexId, d.Depth);
                        break;
                    case 1:
                        _properties.SetTexture(TraceTexId, d.TraceTexture);
                        _properties.SetTexture(HistoryTexId, d.History);
                        break;
                    case 2:
                        _properties.SetTexture(ResolvedTexId, d.Resolved);
                        break;
                }
                context.cmd.DrawProcedural(Matrix4x4.identity, _material, d.ShaderPass, MeshTopology.Triangles, 3, 1, _properties);
                if (d.ShaderPass == 2) context.cmd.SetGlobalFloat(SkyFlagId, 0f);
            }

            sealed class PassData
            {
                public CloudPass Owner;
                public int ShaderPass;
                public Vector4 Trace, Jitter, HistorySize;
                public Matrix4x4 InvViewProj, PrevViewProj;
                public Vector3 Camera, PrevCamera;
                public Vector2 Motion;
                public TextureHandle Depth, TraceTexture, History, Resolved;

                public void CopyFrom(PassData other, int shaderPass)
                {
                    Owner = other.Owner;
                    ShaderPass = shaderPass;
                    Trace = other.Trace;
                    Jitter = other.Jitter;
                    HistorySize = other.HistorySize;
                    InvViewProj = other.InvViewProj;
                    PrevViewProj = other.PrevViewProj;
                    Camera = other.Camera;
                    PrevCamera = other.PrevCamera;
                    Motion = other.Motion;
                }
            }
        }
    }
}
