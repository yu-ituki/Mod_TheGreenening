using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.Json;
using Godot;

namespace TheGreenening.Optimizer;

public sealed class OptimizerConfig
{
    public bool Enabled { get; set; } = true;
    public bool Diagnostics { get; set; } = false;

    // Display / Frame pacing (optional overrides; keep false/0 to respect in-game settings)
    public bool ForceDisableVsync { get; set; } = false;
    public int ForceMaxFps { get; set; } = 0;

    // GPU / Rendering optimizations
    public bool DisableVolumetricFog { get; set; } = true;
    public bool DisableSsao { get; set; } = true;
    public bool DisableSsil { get; set; } = true;
    public bool DisableSdfgi { get; set; } = true;
    public bool DisableSsr { get; set; } = true;
    public bool DisableGlow { get; set; } = true;
    public bool DisableTaa { get; set; } = true;
    public int MaxMsaa { get; set; } = 0; // 0=Disabled, 1=2x, 2=4x, 3=8x
    public int MaxShadowSize { get; set; } = 2048; // 0 = keep game setting
    public int MaxShadowFilter { get; set; } = 2; // 0=Hard, 1=SoftVeryLow, 2=SoftLow, -1=keep
    public bool DisableShadows { get; set; } = false;
    public bool DisableBlurVignette { get; set; } = true;
    public bool DisableGodRays { get; set; } = true;
    public bool DisableCookieLight { get; set; } = true;

    // CPU / Gameplay optimizations
    public bool FixSilhouetteSpam { get; set; } = true;
    public bool FastGroundTextureUpdate { get; set; } = true;
    public int GroundTextureUpdateIntervalFrames { get; set; } = 2;
    public bool ThrottleUiUpdates { get; set; } = true;
    public int UpgradeScreenUpdateIntervalFrames { get; set; } = 6;
    public int GardenUiUpdateIntervalFrames { get; set; } = 4;
    public bool CacheFogUvInverse { get; set; } = true;
    public int MaxHitGroundEffectsPerFrame { get; set; } = 4;
    public int MaxSmallResourceNumbersPerFrame { get; set; } = 6;
}

public static class OptimizerMod
{
    public static OptimizerConfig Config { get; private set; } = new();

    private static bool _initialized;
    private static int _frameCount;
    private static EnvType _lastEnv = (EnvType)(-1);
    private static int _reapplyCountdown;
    private static bool _dumpedDiag;

    private static int _lastSilhouetteUpdateFrame = -1;
    private static int _groundFrameCounter;
    private static int _hitEffectsThisFrame;
    private static int _resourceNumbersThisFrame;
    private static bool _uiDirty;
    private static int _uiUpdateFrameCounter;
    private static int _upgradeScreenCounter;
    private static int _gardenUiCounter;

    // Fast RGBA8 ground fog buffer (eliminates thousands of per-pixel SetPixel P/Invoke calls)
    private static readonly FieldInfo GroundRenderImageField =
        typeof(GroundRenderer).GetField("renderImage", BindingFlags.Instance | BindingFlags.NonPublic);
    private static byte[] _groundBuffer;
    private static int _groundWidth;
    private static int _groundHeight;
    private static bool _groundBufferDirty;
    private static byte _fullR, _fullG, _fullB, _fullA;
    private static byte _noR, _noG, _noB, _noA;

    public static void Init()
    {
        if (_initialized) return;
        _initialized = true;
        LoadConfig();
        GD.Print("[Optimizer] Loaded. Enabled=" + Config.Enabled);
    }

    private static void LoadConfig()
    {
        try
        {
            string exePath = OS.GetExecutablePath();
            if (!string.IsNullOrEmpty(exePath))
            {
                string dir = Path.GetDirectoryName(exePath) ?? ".";
                string cfgPath = Path.Combine(dir, "optimizer.json");
                if (File.Exists(cfgPath))
                {
                    string json = File.ReadAllText(cfgPath);
                    var loaded = JsonSerializer.Deserialize<OptimizerConfig>(json, new JsonSerializerOptions
                    {
                        PropertyNameCaseInsensitive = true,
                        ReadCommentHandling = JsonCommentHandling.Skip,
                        AllowTrailingCommas = true
                    });
                    if (loaded != null)
                    {
                        Config = loaded;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            GD.PrintErr("[Optimizer] Config load error: " + ex.Message);
        }
    }

    public static void OnMainReady(Main main)
    {
        Init();
        if (!Config.Enabled) return;
        _reapplyCountdown = 8;
        ApplyAllOptimizations(main);
    }

    public static void OnMainProcess(Main main, double delta)
    {
        if (!_initialized) Init();
        if (!Config.Enabled) return;

        _frameCount++;
        _hitEffectsThisFrame = 0;
        _resourceNumbersThisFrame = 0;

        if (_uiDirty)
        {
            _uiUpdateFrameCounter++;
            if (_uiUpdateFrameCounter >= 3)
            {
                _uiDirty = false;
                _uiUpdateFrameCounter = 0;
                if (World.inst != null && GodotObject.IsInstanceValid(World.inst) &&
                    World.inst.ingameUI != null && GodotObject.IsInstanceValid(World.inst.ingameUI) &&
                    World.inst.ingameUI.resourcesUI != null && GodotObject.IsInstanceValid(World.inst.ingameUI.resourcesUI))
                {
                    World.inst.ingameUI.resourcesUI.UpdateAmounts();
                }
            }
        }

        if (main != null)
        {
            if (main.currentEnv != _lastEnv)
            {
                _lastEnv = main.currentEnv;
                _reapplyCountdown = 6;
                _upgradeScreenCounter = 9999;
                _gardenUiCounter = 9999;
                _groundFrameCounter = 9999;
                _lastSilhouetteUpdateFrame = -1;
                ApplyAllOptimizations(main);
            }
            else if (_reapplyCountdown > 0)
            {
                _reapplyCountdown--;
                if (_reapplyCountdown == 0)
                {
                    ApplyAllOptimizations(main);
                }
            }

            // Guard against Main.SwitchToSequence / FlushBloom re-enabling Glow asynchronously
            if (Config.DisableGlow)
            {
                var curEnv = main.GetCurrentScene()?.environment;
                if (curEnv != null && curEnv.GlowEnabled)
                {
                    curEnv.GlowEnabled = false;
                }
            }

            if (Config.Diagnostics && !_dumpedDiag && _frameCount == 45)
            {
                _dumpedDiag = true;
                DumpDiagnostics(main);
            }
        }
    }

    public static void OnAfterApplyQualityLevel(GameSettings settings)
    {
        if (!_initialized) Init();
        if (!Config.Enabled) return;
        if (Main.inst != null)
        {
            ApplyAllOptimizations(Main.inst);
        }
        else if (settings != null)
        {
            ApplyViewportAndShadows(settings.GetViewport());
        }
    }

    private static void ApplyAllOptimizations(Main main)
    {
        try
        {
            if (main == null) return;

            ApplyViewportAndShadows(main.GetViewport());

            OptimizeEnvironment(main.title?.environment);
            OptimizeEnvironment(main.world?.environment);
            OptimizeEnvironment(main.upgrades?.environment);
            OptimizeEnvironment(main.garden?.environment);

            var root = main.GetTree()?.Root;
            if (root != null)
            {
                OptimizeSceneTree(root);
            }
        }
        catch (Exception ex)
        {
            GD.PrintErr("[Optimizer] ApplyAllOptimizations error: " + ex.Message);
        }
    }

    private static void ApplyViewportAndShadows(Viewport vp)
    {
        if (vp != null)
        {
            if (Config.DisableTaa && vp.UseTaa)
            {
                vp.UseTaa = false;
            }
            if (Config.MaxMsaa >= 0 && (int)vp.Msaa3D > Config.MaxMsaa)
            {
                vp.Msaa3D = (Viewport.Msaa)Config.MaxMsaa;
            }
        }

        if (Config.MaxShadowSize > 0)
        {
            RenderingServer.DirectionalShadowAtlasSetSize(Config.MaxShadowSize, is16Bits: true);
        }
        if (Config.MaxShadowFilter >= 0)
        {
            var filter = (RenderingServer.ShadowQuality)Config.MaxShadowFilter;
            RenderingServer.DirectionalSoftShadowFilterSetQuality(filter);
            RenderingServer.PositionalSoftShadowFilterSetQuality(filter);
        }

        if (Config.ForceDisableVsync)
        {
            DisplayServer.WindowSetVsyncMode(DisplayServer.VSyncMode.Disabled);
        }
        if (Config.ForceMaxFps > 0)
        {
            Engine.MaxFps = Config.ForceMaxFps;
        }
    }

    private static void OptimizeEnvironment(Godot.Environment env)
    {
        if (env == null) return;
        if (Config.DisableVolumetricFog && env.VolumetricFogEnabled) env.VolumetricFogEnabled = false;
        if (Config.DisableSsao && env.SsaoEnabled) env.SsaoEnabled = false;
        if (Config.DisableSsil && env.SsilEnabled) env.SsilEnabled = false;
        if (Config.DisableSdfgi && env.SdfgiEnabled) env.SdfgiEnabled = false;
        if (Config.DisableSsr && env.SsrEnabled) env.SsrEnabled = false;
        if (Config.DisableGlow && env.GlowEnabled) env.GlowEnabled = false;
    }

    private static void OptimizeSceneTree(Node root)
    {
        var stack = new Stack<Node>(256);
        stack.Push(root);
        while (stack.Count > 0)
        {
            var n = stack.Pop();

            if (n is WorldEnvironment we && we.Environment != null)
            {
                OptimizeEnvironment(we.Environment);
            }
            else if (n is WorldEffects effects)
            {
                if (Config.DisableGodRays)
                {
                    DisableColorRectEffect(effects.godRaysLeft);
                    DisableColorRectEffect(effects.godRaysRight);
                }
                if (Config.DisableCookieLight && effects.cookieLight != null)
                {
                    effects.cookieLight.Visible = false;
                }
            }
            else if (n is ColorRect cr && cr.Material is ShaderMaterial sm && sm.Shader != null)
            {
                string path = sm.Shader.ResourcePath ?? string.Empty;
                if (Config.DisableBlurVignette && path.IndexOf("BlurVignette", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    DisableColorRectEffect(cr);
                }
                else if (Config.DisableGodRays && path.IndexOf("GodRays", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    DisableColorRectEffect(cr);
                }
            }
            else if (n is Light3D light)
            {
                if (Config.DisableShadows && light.ShadowEnabled)
                {
                    light.ShadowEnabled = false;
                }
                if (Config.DisableCookieLight && light.Name.ToString().IndexOf("CookieLight", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    light.Visible = false;
                }
            }

            int cc = n.GetChildCount();
            for (int i = 0; i < cc; i++)
            {
                stack.Push(n.GetChild(i));
            }
        }
    }

    private static void DisableColorRectEffect(ColorRect cr)
    {
        if (cr == null) return;
        cr.Color = Colors.Transparent;
        cr.Modulate = Colors.Transparent;
        cr.Material = null;
        cr.Visible = false;
    }

    // --- CPU Optimization 1: Fast byte[] buffer for GroundRenderer (eliminates per-pixel SetPixel P/Invoke) ---

    public static void OnGroundInit(GroundRenderer gr)
    {
        _lastSilhouetteUpdateFrame = -1;
        _groundBufferDirty = false;
        if (!Config.Enabled || !Config.FastGroundTextureUpdate || gr == null) return;

        try
        {
            var img = GroundRenderImageField?.GetValue(gr) as Image;
            if (img == null || img.GetFormat() != Image.Format.Rgba8)
            {
                _groundBuffer = null;
                return;
            }
            int w = img.GetWidth();
            int h = img.GetHeight();
            if (w <= 0 || h <= 0)
            {
                _groundBuffer = null;
                return;
            }

            _groundWidth = w;
            _groundHeight = h;
            int totalBytes = w * h * 4;
            if (_groundBuffer == null || _groundBuffer.Length != totalBytes)
            {
                _groundBuffer = new byte[totalBytes];
            }

            CacheFogColors(gr);
            FillBuffer(_fullR, _fullG, _fullB, _fullA);
        }
        catch (Exception ex)
        {
            GD.PrintErr("[Optimizer] OnGroundInit error: " + ex.Message);
            _groundBuffer = null;
        }
    }

    public static void OnGroundFill(GroundRenderer gr, bool green)
    {
        if (!Config.Enabled || !Config.FastGroundTextureUpdate || _groundBuffer == null || gr == null) return;
        CacheFogColors(gr);
        if (green)
            FillBuffer(_noR, _noG, _noB, _noA);
        else
            FillBuffer(_fullR, _fullG, _fullB, _fullA);
        _groundBufferDirty = false;
    }

    private static void CacheFogColors(GroundRenderer gr)
    {
        Color full = gr.fullFogColor;
        Color none = gr.noFogColor;
        _fullR = (byte)Math.Clamp((int)(full.R * 255f + 0.5f), 0, 255);
        _fullG = (byte)Math.Clamp((int)(full.G * 255f + 0.5f), 0, 255);
        _fullB = (byte)Math.Clamp((int)(full.B * 255f + 0.5f), 0, 255);
        _fullA = (byte)Math.Clamp((int)(full.A * 255f + 0.5f), 0, 255);
        _noR = (byte)Math.Clamp((int)(none.R * 255f + 0.5f), 0, 255);
        _noG = (byte)Math.Clamp((int)(none.G * 255f + 0.5f), 0, 255);
        _noB = (byte)Math.Clamp((int)(none.B * 255f + 0.5f), 0, 255);
        _noA = (byte)Math.Clamp((int)(none.A * 255f + 0.5f), 0, 255);
    }

    private static void FillBuffer(byte r, byte g, byte b, byte a)
    {
        byte[] buf = _groundBuffer;
        if (buf == null) return;
        for (int i = 0; i < buf.Length; i += 4)
        {
            buf[i] = r;
            buf[i + 1] = g;
            buf[i + 2] = b;
            buf[i + 3] = a;
        }
    }

    public static bool OnFastFogPixel(GroundRenderer gr, int x, int y, float health)
    {
        if (!Config.Enabled || !Config.FastGroundTextureUpdate || _groundBuffer == null) return false;
        if ((uint)x >= (uint)_groundWidth || (uint)y >= (uint)_groundHeight) return true;

        int idx = (y * _groundWidth + x) * 4;
        if (health == 0f)
        {
            _groundBuffer[idx] = _noR;
            _groundBuffer[idx + 1] = _noG;
            _groundBuffer[idx + 2] = _noB;
            _groundBuffer[idx + 3] = _noA;
        }
        else
        {
            float t = Math.Clamp((1f - health) * 0.8f, 0f, 1f);
            _groundBuffer[idx] = (byte)Math.Clamp((int)(_fullR + (_noR - _fullR) * t + 0.5f), 0, 255);
            _groundBuffer[idx + 1] = (byte)Math.Clamp((int)(_fullG + (_noG - _fullG) * t + 0.5f), 0, 255);
            _groundBuffer[idx + 2] = (byte)Math.Clamp((int)(_fullB + (_noB - _fullB) * t + 0.5f), 0, 255);
            _groundBuffer[idx + 3] = (byte)Math.Clamp((int)(_fullA + (_noA - _fullA) * t + 0.5f), 0, 255);
        }
        _groundBufferDirty = true;
        return true;
    }

    public static void OnAfterGroundProcess(GroundRenderer gr)
    {
        if (!Config.Enabled || !Config.FastGroundTextureUpdate || !_groundBufferDirty || _groundBuffer == null || gr == null)
            return;

        try
        {
            var img = GroundRenderImageField?.GetValue(gr) as Image;
            if (img != null && gr.renderTexture != null)
            {
                img.SetData(_groundWidth, _groundHeight, false, Image.Format.Rgba8, _groundBuffer);
                gr.renderTexture.Update(img);
            }
            _groundBufferDirty = false;
        }
        catch (Exception ex)
        {
            GD.PrintErr("[Optimizer] OnAfterGroundProcess error: " + ex.Message);
            _groundBufferDirty = false;
        }
    }

    // --- CPU Optimization 2 & 3: UpgradeScreen & Garden UI throttling ---

    public static bool ShouldUpdateUpgradeElements()
    {
        if (!Config.Enabled || Config.UpgradeScreenUpdateIntervalFrames <= 1) return true;
        _upgradeScreenCounter++;
        if (_upgradeScreenCounter >= Config.UpgradeScreenUpdateIntervalFrames)
        {
            _upgradeScreenCounter = 0;
            return true;
        }
        return false;
    }

    public static bool ShouldUpdateGardenUi()
    {
        if (!Config.Enabled || Config.GardenUiUpdateIntervalFrames <= 1) return true;
        _gardenUiCounter++;
        if (_gardenUiCounter >= Config.GardenUiUpdateIntervalFrames)
        {
            _gardenUiCounter = 0;
            return true;
        }
        return false;
    }

    // --- CPU Optimization 4: Cached groundInverse in FogState.GetUV ---

    public static Vector2 FastGetUV(GroundRenderer gr, Vector3 worldPos)
    {
        Vector3 local = (Config.Enabled && Config.CacheFogUvInverse)
            ? gr.groundInverse * worldPos
            : gr.GlobalTransform.AffineInverse() * worldPos;
        return new Vector2(local.X / gr.size.X + 0.5f, local.Z / gr.size.Y + 0.5f);
    }

    // --- CPU Optimization 5: O(1) swap-remove for ObjectPool<T>.Return ---

    public static bool FastPoolRemove<T>(List<T> activeObjects, T obj)
    {
        int count = activeObjects.Count;
        var cmp = EqualityComparer<T>.Default;
        for (int i = count - 1; i >= 0; i--)
        {
            if (cmp.Equals(activeObjects[i], obj))
            {
                int last = count - 1;
                if (i != last)
                {
                    activeObjects[i] = activeObjects[last];
                }
                activeObjects.RemoveAt(last);
                return true;
            }
        }
        return false;
    }

    // --- Existing CPU optimizations ---

    public static bool ShouldUpdateSilhouettes(Texture2D tex)
    {
        if (!Config.Enabled || !Config.FixSilhouetteSpam) return true;
        if (_lastSilhouetteUpdateFrame == _frameCount) return false;
        _lastSilhouetteUpdateFrame = _frameCount;
        return true;
    }

    public static bool ShouldUpdateGroundTexture()
    {
        if (!Config.Enabled || Config.GroundTextureUpdateIntervalFrames <= 1) return true;
        _groundFrameCounter++;
        if (_groundFrameCounter >= Config.GroundTextureUpdateIntervalFrames)
        {
            _groundFrameCounter = 0;
            return true;
        }
        return false;
    }

    public static bool AllowHitGroundEffect()
    {
        if (!Config.Enabled || Config.MaxHitGroundEffectsPerFrame <= 0) return true;
        if (_hitEffectsThisFrame >= Config.MaxHitGroundEffectsPerFrame) return false;
        _hitEffectsThisFrame++;
        return true;
    }

    public static bool AllowResourceNumber(int numberSize)
    {
        if (!Config.Enabled || Config.MaxSmallResourceNumbersPerFrame <= 0) return true;
        if (numberSize != 0) return true;
        if (_resourceNumbersThisFrame >= Config.MaxSmallResourceNumbersPerFrame) return false;
        _resourceNumbersThisFrame++;
        return true;
    }

    public static bool InterceptIngameUiUpdate()
    {
        if (!Config.Enabled || !Config.ThrottleUiUpdates) return false;
        _uiDirty = true;
        return true;
    }

    private static void DumpDiagnostics(Main main)
    {
        try
        {
            var vp = main.GetViewport();
            GD.Print($"[Optimizer][Diag] FPS={Performance.GetMonitor(Performance.Monitor.TimeFps):F1} " +
                     $"ProcMs={Performance.GetMonitor(Performance.Monitor.TimeProcess) * 1000.0:F2} " +
                     $"PhysMs={Performance.GetMonitor(Performance.Monitor.TimePhysicsProcess) * 1000.0:F2} " +
                     $"DrawCalls={Performance.GetMonitor(Performance.Monitor.RenderTotalDrawCallsInFrame):F0} " +
                     $"Prims={Performance.GetMonitor(Performance.Monitor.RenderTotalPrimitivesInFrame):F0}");
            GD.Print($"[Optimizer][Diag] VP Scale3D={vp.Scaling3DScale} MSAA={vp.Msaa3D} TAA={vp.UseTaa} VSync={DisplayServer.WindowGetVsyncMode()}");
        }
        catch { }
    }
}
