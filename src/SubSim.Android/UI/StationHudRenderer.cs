using Android.Content;
using Android.Graphics;
using Android.Views;
using SubSim.Android.Scripts;
using SubSim.Core.Missions;
using SubSim.Core.Submarine;
using SubSim.Core.Weapons;
using SubSim.Core.World;
using AndroidColor = Android.Graphics.Color;
using AndroidView = Android.Views.View;

namespace SubSim.Android.UI;

/// <summary>
/// Hardware-accelerated native Android Canvas HUD overlay for Iron Depth.
/// Provides thumb-ergonomic WWII brass &amp; crimson-lit controls for all 4 submarine stations
/// (<see cref="ControlStation.Helm"/>, <see cref="ControlStation.Periscope"/>,
/// <see cref="ControlStation.Hydrophone"/>, <see cref="ControlStation.DeckGun"/>),
/// a toggleable 2D tactical plot (<see cref="TacticalPlotOverlay"/>), time compression,
/// and a Mission Select / Free Play drawer. Strictly zero heap allocations in <see cref="OnDraw"/>.
/// </summary>
public sealed class StationHudRenderer : AndroidView
{
    private const int MaxButtons = 48;
    private const float DegToRad = MathF.PI / 180f;
    private const float RadToDeg = 180f / MathF.PI;

    private enum ButtonId : byte
    {
        None = 0,
        StationHelm,
        StationPeriscope,
        StationHydrophone,
        StationDeckGun,
        CrashDive,
        CycleTime,
        TogglePlot,
        ToggleMenu,

        // Helm controls
        Depth0,
        Depth50,
        Depth150,
        Depth300,
        Depth450,
        RudderM30,
        RudderM10,
        Rudder0,
        RudderP10,
        RudderP30,
        TelegraphStop,
        TelegraphSilent,
        TelegraphOneThird,
        TelegraphTwoThirds,
        TelegraphFull,
        TelegraphFlank,
        BlowDecoy,
        EmergencyRepair,

        // Periscope controls
        PeriscopeToggleMast,
        PeriscopeZoom,
        PeriscopeLock,
        TorpTypeSteam,
        TorpTypeElectric,
        TorpTypeAcoustic,
        Tube0,
        Tube1,
        Tube2,
        Tube3,
        FireSalvo,

        // Hydrophone controls
        ActivePing,

        // Deck gun controls
        DeckGunElevDown,
        DeckGunElevUp,
        FireDeckGun,

        // Menu / Mission Select & Free Play
        Mission1,
        Mission2,
        Mission3,
        Mission4,
        Mission5,
        FreePlayDiffDown,
        FreePlayDiffUp,
        FreePlayTimeCycle,
        FreePlayLaunch,
        RestartMission,
        NextMission,
        CloseMenu,
    }

    private struct HudButton
    {
        public ButtonId Id;
        public float Left;
        public float Top;
        public float Right;
        public float Bottom;
        public string Label;
        public bool Active;
        public bool Danger;
        public bool Disabled;

        public readonly bool Contains(float x, float y) => x >= Left && x <= Right && y >= Top && y <= Bottom;
    }

    private readonly float _density;
    private readonly TacticalPlotOverlay _tacticalPlot;

    // Pre-allocated paints & geometry (zero allocations in OnDraw)
    private readonly Paint _panelBgPaint;
    private readonly Paint _btnBgPaint;
    private readonly Paint _btnActiveBgPaint;
    private readonly Paint _btnDangerBgPaint;
    private readonly Paint _btnDisabledBgPaint;
    private readonly Paint _brassBorderPaint;
    private readonly Paint _dangerBorderPaint;
    private readonly Paint _textPaint;
    private readonly Paint _textSmallPaint;
    private readonly Paint _textLeftPaint;
    private readonly Paint _textAlertPaint;
    private readonly Paint _reticlePaint;
    private readonly Paint _wheelRingPaint;
    private readonly Paint _wheelNeedlePaint;
    private readonly Paint _wheelSignalPaint;

    private readonly RectF _scratchRect = new();
    private readonly RectF _plotRect = new();
    private readonly RectF _menuRect = new();
    private readonly char[] _textBuf = new char[96];

    private readonly HudButton[] _buttons = new HudButton[MaxButtons];
    private int _buttonCount;

    // Pre-allocated tactical copy buffers (zero allocations in OnDraw)
    private readonly TacticalContact[] _contacts = new TacticalContact[SimBridgeScript.MaxShips];
    private readonly TacticalTorpedo[] _torpedoes = new TacticalTorpedo[SimBridgeScript.MaxTorpedoes];
    private readonly TacticalDecoy[] _decoys = new TacticalDecoy[SimBridgeScript.MaxDecoys];
    private readonly TacticalSonarEcho[] _echoes = new TacticalSonarEcho[SimBridgeScript.MaxSonarEchoes];

    private volatile SimBridgeScript? _simBridge;
    private HudSnapshot _snap;
    private bool _isActive = true;
    private bool _showPlot;
    private bool _showMenu;
    private int _freePlayDifficulty = 2;
    private int _freePlayTimeIndex = -1; // -1 = Random, 0..3 = TimeOfDay

    // Touch drag tracking for bearing wheel / viewport pan
    private bool _draggingWheel;
    private bool _draggingViewport;
    private float _lastTouchX;
    private float _lastTouchY;
    private float _dragTotalPx;
    private float _wheelCenterX;
    private float _wheelCenterY;
    private float _wheelRadius;
    private bool _wheelVisible;

    private static readonly string[] TimeOfDayNames = ["RANDOM", "DAWN", "OVERCAST", "NIGHT", "STORM"];
    private static readonly string[] MissionLabels =
    [
        "1. DAWN CONVOY AMBUSH",
        "2. LONE TANKER",
        "3. SILENT PASSAGE",
        "4. NIGHT WOLFPACK",
        "5. THE GAUNTLET",
    ];

    public StationHudRenderer(Context context) : base(context)
    {
        _density = context.Resources?.DisplayMetrics?.Density ?? 2.0f;
        _tacticalPlot = new TacticalPlotOverlay(_density);

        float d = MathF.Max(1f, _density);

        _panelBgPaint = new Paint(PaintFlags.AntiAlias)
        {
            Color = AndroidColor.Argb(204, 14, 16, 18),
        };
        _panelBgPaint.SetStyle(Paint.Style.Fill);

        _btnBgPaint = new Paint(PaintFlags.AntiAlias)
        {
            Color = AndroidColor.Argb(196, 26, 28, 30),
        };
        _btnBgPaint.SetStyle(Paint.Style.Fill);

        _btnActiveBgPaint = new Paint(PaintFlags.AntiAlias)
        {
            Color = AndroidColor.Argb(228, 134, 92, 28),
        };
        _btnActiveBgPaint.SetStyle(Paint.Style.Fill);

        _btnDangerBgPaint = new Paint(PaintFlags.AntiAlias)
        {
            Color = AndroidColor.Argb(228, 158, 28, 24),
        };
        _btnDangerBgPaint.SetStyle(Paint.Style.Fill);

        _btnDisabledBgPaint = new Paint(PaintFlags.AntiAlias)
        {
            Color = AndroidColor.Argb(120, 22, 22, 24),
        };
        _btnDisabledBgPaint.SetStyle(Paint.Style.Fill);

        _brassBorderPaint = new Paint(PaintFlags.AntiAlias)
        {
            Color = AndroidColor.Argb(215, 192, 152, 82),
            StrokeWidth = 1.6f * d,
        };
        _brassBorderPaint.SetStyle(Paint.Style.Stroke);

        _dangerBorderPaint = new Paint(PaintFlags.AntiAlias)
        {
            Color = AndroidColor.Argb(240, 245, 76, 62),
            StrokeWidth = 2.0f * d,
        };
        _dangerBorderPaint.SetStyle(Paint.Style.Stroke);

        _textPaint = new Paint(PaintFlags.AntiAlias)
        {
            Color = AndroidColor.Argb(245, 240, 232, 206),
            TextSize = 12f * d,
            TextAlign = Paint.Align.Center,
        };

        _textSmallPaint = new Paint(PaintFlags.AntiAlias)
        {
            Color = AndroidColor.Argb(220, 214, 204, 174),
            TextSize = 10.5f * d,
            TextAlign = Paint.Align.Center,
        };

        _textLeftPaint = new Paint(PaintFlags.AntiAlias)
        {
            Color = AndroidColor.Argb(240, 238, 228, 200),
            TextSize = 11.5f * d,
            TextAlign = Paint.Align.Left,
        };

        _textAlertPaint = new Paint(PaintFlags.AntiAlias)
        {
            Color = AndroidColor.Argb(255, 255, 98, 72),
            TextSize = 13.5f * d,
            TextAlign = Paint.Align.Center,
        };

        _reticlePaint = new Paint(PaintFlags.AntiAlias)
        {
            Color = AndroidColor.Argb(170, 215, 235, 200),
            StrokeWidth = 1.4f * d,
        };
        _reticlePaint.SetStyle(Paint.Style.Stroke);

        _wheelRingPaint = new Paint(PaintFlags.AntiAlias)
        {
            Color = AndroidColor.Argb(215, 186, 148, 78),
            StrokeWidth = 2.4f * d,
        };
        _wheelRingPaint.SetStyle(Paint.Style.Stroke);

        _wheelNeedlePaint = new Paint(PaintFlags.AntiAlias)
        {
            Color = AndroidColor.Argb(245, 92, 242, 194),
            StrokeWidth = 2.6f * d,
        };

        _wheelSignalPaint = new Paint(PaintFlags.AntiAlias)
        {
            Color = AndroidColor.Argb(230, 248, 176, 56),
            StrokeWidth = 3.0f * d,
        };

        SetWillNotDraw(false);
    }

    public void BindSimBridge(SimBridgeScript bridge)
    {
        _simBridge = bridge;
        PostInvalidateOnAnimation();
    }

    public void SetActive(bool active)
    {
        _isActive = active;
        if (active)
        {
            PostInvalidateOnAnimation();
        }
    }

    protected override void OnDraw(Canvas canvas)
    {
        base.OnDraw(canvas);

        SimBridgeScript? bridge = _simBridge;
        if (bridge is null)
        {
            if (_isActive)
            {
                PostInvalidateOnAnimation();
            }

            return;
        }

        bridge.CopyHudSnapshot(out _snap);
        float w = Width;
        float h = Height;
        if (w <= 0f || h <= 0f)
        {
            return;
        }

        float d = MathF.Max(1f, _density);
        _buttonCount = 0;
        _wheelVisible = false;

        // 1. Top telemetry strip
        DrawTopTelemetryBar(canvas, w, d);

        // 2. Center optics / gun reticle (when no modal menu/plot is covering center)
        if (!_showMenu && !_showPlot)
        {
            if (_snap.CurrentStation == ControlStation.Periscope && _snap.PeriscopeRaised)
            {
                DrawPeriscopeHudReticle(canvas, w, h, d);
            }
            else if (_snap.CurrentStation == ControlStation.DeckGun)
            {
                DrawDeckGunReticle(canvas, w, h, d);
            }
        }

        // 3. Alert / Auto-drop / Damage warning banner
        DrawAlertBanner(canvas, w, d);

        // 4. Station-specific left/right thumb controls
        if (!_showMenu && _snap.Outcome == MissionOutcome.InProgress)
        {
            switch (_snap.CurrentStation)
            {
                case ControlStation.Helm:
                    DrawHelmControls(canvas, w, h, d);
                    break;
                case ControlStation.Periscope:
                    DrawPeriscopeControls(canvas, w, h, d);
                    break;
                case ControlStation.Hydrophone:
                    DrawHydrophoneControls(canvas, w, h, d);
                    break;
                case ControlStation.DeckGun:
                    DrawDeckGunControls(canvas, w, h, d);
                    break;
            }
        }

        // 5. Bottom station switcher bar + CRASH DIVE button
        DrawBottomStationBar(canvas, w, h, d);

        // 6. Toggleable 2D Tactical Plot
        if (_showPlot && !_showMenu)
        {
            bridge.CopyTacticalData(
                _contacts, out int cCount,
                _torpedoes, out int tCount,
                _decoys, out int dCount,
                _echoes, out int eCount);

            float plotW = MathF.Min(w * 0.44f, h * 0.68f);
            float plotH = plotW;
            _plotRect.Set((w - plotW) * 0.5f, 54f * d, (w + plotW) * 0.5f, 54f * d + plotH);

            _tacticalPlot.Draw(
                canvas,
                _plotRect,
                d,
                in _snap,
                _contacts.AsSpan(0, cCount),
                _torpedoes.AsSpan(0, tCount),
                _decoys.AsSpan(0, dCount),
                _echoes.AsSpan(0, eCount));
        }

        // 7. Mission Select & Free Play Drawer OR Mission Outcome Banner
        if (_showMenu)
        {
            DrawMissionMenuDrawer(canvas, w, h, d);
        }
        else if (_snap.Outcome != MissionOutcome.InProgress)
        {
            DrawOutcomeBanner(canvas, w, h, d);
        }

        // 8. Render all registered buttons in one zero-alloc pass
        for (int i = 0; i < _buttonCount; i++)
        {
            DrawButton(canvas, in _buttons[i], d);
        }

        if (_isActive && (!_snap.IsPaused || _showMenu))
        {
            PostInvalidateOnAnimation();
        }
    }

    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (e is null)
        {
            return false;
        }

        SimBridgeScript? bridge = _simBridge;
        if (bridge is null)
        {
            return false;
        }

        float x = e.GetX();
        float y = e.GetY();

        switch (e.ActionMasked)
        {
            case MotionEventActions.Down:
                // When the modal menu is open, only buttons inside the menu drawer (or ToggleMenu) are interactive.
                if (_showMenu)
                {
                    for (int i = _buttonCount - 1; i >= 0; i--)
                    {
                        ButtonId bid = _buttons[i].Id;
                        bool isMenuButton = bid == ButtonId.ToggleMenu ||
                                            (bid >= ButtonId.Mission1 && bid <= ButtonId.CloseMenu);
                        if (isMenuButton && _buttons[i].Contains(x, y))
                        {
                            if (!_buttons[i].Disabled)
                            {
                                HandleButtonClick(bridge, bid);
                            }

                            return true;
                        }
                    }

                    // Consume all touches while menu is open so underlying controls/viewport don't trigger.
                    return true;
                }

                // Check registered buttons top-down (last drawn wins)
                for (int i = _buttonCount - 1; i >= 0; i--)
                {
                    if (_buttons[i].Contains(x, y))
                    {
                        if (!_buttons[i].Disabled)
                        {
                            HandleButtonClick(bridge, _buttons[i].Id);
                        }

                        return true;
                    }
                }

                // Check hydrophone 360-degree bearing wheel
                if (_wheelVisible && !_showMenu)
                {
                    float dx = x - _wheelCenterX;
                    float dy = y - _wheelCenterY;
                    if (dx * dx + dy * dy <= (_wheelRadius + 16f * _density) * (_wheelRadius + 16f * _density))
                    {
                        _draggingWheel = true;
                        UpdateWheelBearing(bridge, x, y);
                        return true;
                    }
                }

                // Consume taps inside open modal menu/plot
                if (_showMenu && _menuRect.Contains(x, y))
                {
                    return true;
                }

                if (_showPlot && _plotRect.Contains(x, y))
                {
                    return true;
                }

                // Viewport drag for Periscope / DeckGun / Hydrophone pan
                if (_snap.CurrentStation is ControlStation.Periscope or ControlStation.DeckGun or ControlStation.Hydrophone)
                {
                    _draggingViewport = true;
                    _lastTouchX = x;
                    _lastTouchY = y;
                    _dragTotalPx = 0f;
                    return true;
                }

                return false;

            case MotionEventActions.Move:
                if (_draggingWheel)
                {
                    UpdateWheelBearing(bridge, x, y);
                    return true;
                }

                if (_draggingViewport)
                {
                    float dx = x - _lastTouchX;
                    float dy = y - _lastTouchY;
                    _lastTouchX = x;
                    _lastTouchY = y;
                    _dragTotalPx += MathF.Abs(dx) + MathF.Abs(dy);

                    float widthSafe = MathF.Max(1f, Width);
                    if (_snap.CurrentStation == ControlStation.Periscope)
                    {
                        float sens = _snap.PeriscopeZoomLevel >= 5f ? 42f : 120f;
                        bridge.EnqueuePanPeriscope((dx / widthSafe) * sens);
                    }
                    else if (_snap.CurrentStation == ControlStation.DeckGun)
                    {
                        bridge.EnqueuePanDeckGun((dx / widthSafe) * 120f);
                        bridge.EnqueueAdjustDeckGunElevation((-dy / MathF.Max(1f, Height)) * 30f);
                    }
                    else if (_snap.CurrentStation == ControlStation.Hydrophone)
                    {
                        bridge.EnqueueSetHydrophoneBearing(_snap.HydrophoneBearingDeg + (dx / widthSafe) * 180f);
                    }

                    return true;
                }

                return false;

            case MotionEventActions.Up:
            case MotionEventActions.Cancel:
                bool consumed = _draggingWheel || _draggingViewport;
                if (_draggingViewport && _dragTotalPx < 18f * _density && _snap.CurrentStation == ControlStation.Periscope)
                {
                    bridge.EnqueueLockPeriscopeTarget();
                }

                _draggingWheel = false;
                _draggingViewport = false;
                return consumed;
        }

        return false;
    }

    // -------------------------------------------------------------------------
    // HUD Layout & Rendering Sections (Zero Heap Allocations)
    // -------------------------------------------------------------------------

    private void DrawTopTelemetryBar(Canvas canvas, float w, float d)
    {
        float barH = 44f * d;
        _scratchRect.Set(0f, 0f, w, barH);
        canvas.DrawRect(_scratchRect, _panelBgPaint);
        canvas.DrawLine(0f, barH, w, barH, _brassBorderPaint);

        // Right-side utility buttons: MENU, PLOT, TIME
        float btnW = 64f * d;
        float btnH = 32f * d;
        float top = 6f * d;
        float gap = 6f * d;
        float rx = w - 8f * d;

        AddButton(ButtonId.ToggleMenu, rx - btnW, top, rx, top + btnH, "MENU", active: _showMenu);
        rx -= btnW + gap;
        AddButton(ButtonId.TogglePlot, rx - btnW, top, rx, top + btnH, "PLOT", active: _showPlot);
        rx -= btnW + gap;

        string timeLabel = _snap.TimeCompressionScale switch
        {
            2 => "2X",
            4 => "4X",
            8 => "8X",
            _ => "1X",
        };
        AddButton(ButtonId.CycleTime, rx - 52f * d, top, rx, top + btnH, timeLabel, active: _snap.TimeCompressionScale > 1);

        // Left telemetry readout (formatted into pre-allocated char[] buffer)
        int len = FormatTelemetryLine1(_textBuf, in _snap);
        canvas.DrawText(_textBuf, 0, len, 10f * d, 18f * d, _textLeftPaint);

        int len2 = FormatTelemetryLine2(_textBuf, in _snap);
        canvas.DrawText(_textBuf, 0, len2, 10f * d, 36f * d, _textLeftPaint);
    }

    private void DrawBottomStationBar(Canvas canvas, float w, float h, float d)
    {
        float btnW = 76f * d;
        float crashW = 98f * d;
        float btnH = 38f * d;
        float gap = 6f * d;
        float totalW = btnW * 4f + crashW + gap * 4f;
        float x = (w - totalW) * 0.5f;
        float top = h - btnH - 8f * d;

        AddButton(ButtonId.StationHelm, x, top, x + btnW, top + btnH, "HELM", active: _snap.CurrentStation == ControlStation.Helm);
        x += btnW + gap;
        AddButton(ButtonId.StationPeriscope, x, top, x + btnW, top + btnH, "SCOPE", active: _snap.CurrentStation == ControlStation.Periscope);
        x += btnW + gap;
        AddButton(ButtonId.StationHydrophone, x, top, x + btnW, top + btnH, "HYDRO", active: _snap.CurrentStation == ControlStation.Hydrophone);
        x += btnW + gap;
        AddButton(
            ButtonId.StationDeckGun,
            x, top, x + btnW, top + btnH,
            "GUN",
            active: _snap.CurrentStation == ControlStation.DeckGun,
            disabled: _snap.DepthFeet > 0.1f);
        x += btnW + gap;
        AddButton(ButtonId.CrashDive, x, top, x + crashW, top + btnH, "CRASH DIVE", danger: true);
    }

    private void DrawHelmControls(Canvas canvas, float w, float h, float d)
    {
        float pad = 10f * d;
        float colW = 72f * d;
        float btnH = 34f * d;
        float gap = 5f * d;
        float top = 56f * d;

        // Left thumb: Depth presets
        AddButton(ButtonId.Depth0, pad, top, pad + colW, top + btnH, "SURF 0", active: _snap.TargetDepthFeet < 10f);
        top += btnH + gap;
        AddButton(ButtonId.Depth50, pad, top, pad + colW, top + btnH, "PERI 50", active: _snap.TargetDepthFeet is >= 10f and < 100f);
        top += btnH + gap;
        AddButton(ButtonId.Depth150, pad, top, pad + colW, top + btnH, "150 FT", active: _snap.TargetDepthFeet is >= 100f and < 225f);
        top += btnH + gap;
        AddButton(ButtonId.Depth300, pad, top, pad + colW, top + btnH, "300 FT", active: _snap.TargetDepthFeet is >= 225f and < 375f);
        top += btnH + gap;
        AddButton(ButtonId.Depth450, pad, top, pad + colW, top + btnH, "450 FT", active: _snap.TargetDepthFeet >= 375f);

        // Rudder strip along bottom-left
        float rTop = h - 94f * d;
        float rW = 42f * d;
        float rx = pad;
        AddButton(ButtonId.RudderM30, rx, rTop, rx + rW, rTop + 34f * d, "-30", active: _snap.RudderDeg <= -20f);
        rx += rW + 4f * d;
        AddButton(ButtonId.RudderM10, rx, rTop, rx + rW, rTop + 34f * d, "-10", active: _snap.RudderDeg is > -20f and < -3f);
        rx += rW + 4f * d;
        AddButton(ButtonId.Rudder0, rx, rTop, rx + rW, rTop + 34f * d, "0", active: MathF.Abs(_snap.RudderDeg) <= 3f);
        rx += rW + 4f * d;
        AddButton(ButtonId.RudderP10, rx, rTop, rx + rW, rTop + 34f * d, "+10", active: _snap.RudderDeg is > 3f and < 20f);
        rx += rW + 4f * d;
        AddButton(ButtonId.RudderP30, rx, rTop, rx + rW, rTop + 34f * d, "+30", active: _snap.RudderDeg >= 20f);

        // Right thumb: Telegraph + Decoy + Emergency Repair
        float rightX = w - pad - colW;
        float rt = 56f * d;
        AddButton(ButtonId.TelegraphFlank, rightX, rt, rightX + colW, rt + 30f * d, "FLANK", active: _snap.Telegraph == TelegraphOrder.Flank);
        rt += 34f * d;
        AddButton(ButtonId.TelegraphFull, rightX, rt, rightX + colW, rt + 30f * d, "FULL", active: _snap.Telegraph == TelegraphOrder.AheadFull);
        rt += 34f * d;
        AddButton(ButtonId.TelegraphTwoThirds, rightX, rt, rightX + colW, rt + 30f * d, "2/3", active: _snap.Telegraph == TelegraphOrder.AheadTwoThirds);
        rt += 34f * d;
        AddButton(ButtonId.TelegraphOneThird, rightX, rt, rightX + colW, rt + 30f * d, "1/3", active: _snap.Telegraph == TelegraphOrder.AheadOneThird);
        rt += 34f * d;
        AddButton(ButtonId.TelegraphSilent, rightX, rt, rightX + colW, rt + 30f * d, "SILENT", active: _snap.Telegraph == TelegraphOrder.Silent);
        rt += 34f * d;
        AddButton(ButtonId.TelegraphStop, rightX, rt, rightX + colW, rt + 30f * d, "STOP", active: _snap.Telegraph == TelegraphOrder.Stop);

        // Decoy & Emergency Repair buttons beside telegraph
        float utilX = rightX - 86f * d;
        float utilTop = h - 134f * d;
        AddButton(
            ButtonId.BlowDecoy,
            utilX, utilTop, utilX + 80f * d, utilTop + 34f * d,
            "DECOY",
            disabled: _snap.DecoyChargesRemaining <= 0 || _snap.AirPercent < DecoySystem.AirCostPercent);
        utilTop += 40f * d;
        AddButton(
            ButtonId.EmergencyRepair,
            utilX, utilTop, utilX + 80f * d, utilTop + 34f * d,
            "REPAIR",
            active: _snap.EmergencyRepairActive,
            danger: _snap.ActiveBurstPipes > 0 || _snap.ActiveSparkingConduits > 0,
            disabled: _snap.ActiveBurstPipes == 0 && _snap.ActiveSparkingConduits == 0);
    }

    private void DrawPeriscopeControls(Canvas canvas, float w, float h, float d)
    {
        float pad = 10f * d;
        float colW = 82f * d;
        float btnH = 34f * d;
        float gap = 6f * d;
        float top = 58f * d;

        // Left thumb: Mast, Zoom, TDC Lock, Torpedo Type
        AddButton(ButtonId.PeriscopeToggleMast, pad, top, pad + colW, top + btnH, _snap.PeriscopeRaised ? "LOWER" : "RAISE", active: _snap.PeriscopeRaised);
        top += btnH + gap;
        AddButton(ButtonId.PeriscopeZoom, pad, top, pad + colW, top + btnH, _snap.PeriscopeZoomLevel >= 5f ? "6X ZOOM" : "1.5X", active: _snap.PeriscopeZoomLevel >= 5f);
        top += btnH + gap;
        AddButton(ButtonId.PeriscopeLock, pad, top, pad + colW, top + btnH, _snap.HasTdcLock ? "LOCKED" : "LOCK TGT", active: _snap.HasTdcLock);
        top += btnH + gap + 6f * d;

        AddButton(ButtonId.TorpTypeSteam, pad, top, pad + colW, top + 28f * d, "STEAM", active: _snap.SelectedTorpedoType == TorpedoType.Steam);
        top += 32f * d;
        AddButton(ButtonId.TorpTypeElectric, pad, top, pad + colW, top + 28f * d, "ELECTRIC", active: _snap.SelectedTorpedoType == TorpedoType.Electric);
        top += 32f * d;
        AddButton(ButtonId.TorpTypeAcoustic, pad, top, pad + colW, top + 28f * d, "ACOUSTIC", active: _snap.SelectedTorpedoType == TorpedoType.AcousticHoming);

        // Right thumb: Bow Tubes T1-T4 + SALVO
        float rx = w - pad - colW;
        float rt = 58f * d;
        AddButton(ButtonId.Tube0, rx, rt, rx + colW, rt + btnH, FormatTubeLabel(1, _snap.Tube0Status), active: _snap.Tube0Status == TubeStatus.Ready);
        rt += btnH + gap;
        AddButton(ButtonId.Tube1, rx, rt, rx + colW, rt + btnH, FormatTubeLabel(2, _snap.Tube1Status), active: _snap.Tube1Status == TubeStatus.Ready);
        rt += btnH + gap;
        AddButton(ButtonId.Tube2, rx, rt, rx + colW, rt + btnH, FormatTubeLabel(3, _snap.Tube2Status), active: _snap.Tube2Status == TubeStatus.Ready);
        rt += btnH + gap;
        AddButton(ButtonId.Tube3, rx, rt, rx + colW, rt + btnH, FormatTubeLabel(4, _snap.Tube3Status), active: _snap.Tube3Status == TubeStatus.Ready);
        rt += btnH + gap + 4f * d;

        bool anyReady = _snap.Tube0Status == TubeStatus.Ready ||
                        _snap.Tube1Status == TubeStatus.Ready ||
                        _snap.Tube2Status == TubeStatus.Ready ||
                        _snap.Tube3Status == TubeStatus.Ready;
        AddButton(ButtonId.FireSalvo, rx, rt, rx + colW, rt + 40f * d, "SALVO", danger: anyReady, disabled: !anyReady);
    }

    private void DrawHydrophoneControls(Canvas canvas, float w, float h, float d)
    {
        // Interactive 360-degree brass bearing wheel on left-center
        _wheelRadius = MathF.Min(w, h) * 0.22f;
        _wheelCenterX = 24f * d + _wheelRadius;
        _wheelCenterY = h * 0.50f;
        _wheelVisible = true;

        canvas.DrawCircle(_wheelCenterX, _wheelCenterY, _wheelRadius, _panelBgPaint);
        canvas.DrawCircle(_wheelCenterX, _wheelCenterY, _wheelRadius, _wheelRingPaint);
        canvas.DrawCircle(_wheelCenterX, _wheelCenterY, _wheelRadius * 0.65f, _reticlePaint);

        // Tick marks every 30 degrees
        for (int deg = 0; deg < 360; deg += 30)
        {
            float rad = deg * DegToRad;
            float sin = MathF.Sin(rad);
            float cos = MathF.Cos(rad);
            canvas.DrawLine(
                _wheelCenterX + sin * (_wheelRadius - 8f * d),
                _wheelCenterY - cos * (_wheelRadius - 8f * d),
                _wheelCenterX + sin * _wheelRadius,
                _wheelCenterY - cos * _wheelRadius,
                _wheelRingPaint);
        }

        // Loudest contact bearing blip
        if (_snap.HasLoudestContact)
        {
            float cRad = _snap.LoudestBearingDeg * DegToRad;
            canvas.DrawLine(
                _wheelCenterX,
                _wheelCenterY,
                _wheelCenterX + MathF.Sin(cRad) * (_wheelRadius * 0.85f),
                _wheelCenterY - MathF.Cos(cRad) * (_wheelRadius * 0.85f),
                _wheelSignalPaint);
        }

        // Trained hydrophone needle
        float hRad = _snap.HydrophoneBearingDeg * DegToRad;
        canvas.DrawLine(
            _wheelCenterX,
            _wheelCenterY,
            _wheelCenterX + MathF.Sin(hRad) * _wheelRadius,
            _wheelCenterY - MathF.Cos(hRad) * _wheelRadius,
            _wheelNeedlePaint);

        // Bearing & SNR readout beneath wheel
        int len = FormatHydrophoneReadout(_textBuf, in _snap);
        canvas.DrawText(_textBuf, 0, len, _wheelCenterX, _wheelCenterY + _wheelRadius + 16f * d, _textPaint);

        // Right-side ACTIVE PING button
        float rx = w - 108f * d;
        float ry = h * 0.50f - 22f * d;
        AddButton(ButtonId.ActivePing, rx, ry, rx + 96f * d, ry + 44f * d, "ACTIVE PING", danger: true);
    }

    private void DrawDeckGunControls(Canvas canvas, float w, float h, float d)
    {
        float pad = 12f * d;
        float top = h * 0.42f;
        AddButton(ButtonId.DeckGunElevUp, pad, top, pad + 82f * d, top + 36f * d, "ELEV +");
        AddButton(ButtonId.DeckGunElevDown, pad, top + 44f * d, pad + 82f * d, top + 80f * d, "ELEV -");

        int len = FormatDeckGunReadout(_textBuf, in _snap);
        canvas.DrawText(_textBuf, 0, len, pad + 41f * d, top - 10f * d, _textPaint);

        float rx = w - 106f * d;
        AddButton(ButtonId.FireDeckGun, rx, top + 14f * d, rx + 94f * d, top + 64f * d, "FIRE GUN", danger: true);
    }

    private void DrawPeriscopeHudReticle(Canvas canvas, float w, float h, float d)
    {
        float cx = w * 0.5f;
        float cy = h * 0.5f;
        float r = MathF.Min(w, h) * 0.34f;
        canvas.DrawCircle(cx, cy, r, _reticlePaint);
        canvas.DrawLine(cx - r, cy, cx + r, cy, _reticlePaint);
        canvas.DrawLine(cx, cy - r * 0.45f, cx, cy + r * 0.45f, _reticlePaint);

        int len = FormatPeriscopeTdcReadout(_textBuf, in _snap);
        canvas.DrawText(_textBuf, 0, len, cx, cy + r + 16f * d, _textPaint);
    }

    private void DrawDeckGunReticle(Canvas canvas, float w, float h, float d)
    {
        float cx = w * 0.5f;
        float cy = h * 0.48f;
        float s = 26f * d;
        canvas.DrawLine(cx - s, cy, cx + s, cy, _reticlePaint);
        canvas.DrawLine(cx, cy - s, cx, cy + s, _reticlePaint);
        canvas.DrawCircle(cx, cy, s * 0.55f, _reticlePaint);
    }

    private void DrawAlertBanner(Canvas canvas, float w, float d)
    {
        if (_snap.AlertBannerTimer > 0f && _snap.LastAlertDropReason != AlertDropReason.None)
        {
            string msg = _snap.LastAlertDropReason switch
            {
                AlertDropReason.EnemyAlert => "1X AUTO-DROP: DESTROYER ALERT!",
                AlertDropReason.SonarLock => "1X AUTO-DROP: ASDIC SONAR LOCK!",
                AlertDropReason.TorpedoImpact => "1X AUTO-DROP: TORPEDO IMPACT!",
                AlertDropReason.DepthChargeDrop => "1X AUTO-DROP: DEPTH CHARGES IN WATER!",
                _ => "1X REAL-TIME",
            };
            canvas.DrawText(msg, w * 0.5f, 62f * d, _textAlertPaint);
        }
        else if (_snap.ActiveBurstPipes > 0 || _snap.ActiveSparkingConduits > 0)
        {
            canvas.DrawText("CABIN DAMAGE: FLOODING / ELECTRICAL ARCS!", w * 0.5f, 62f * d, _textAlertPaint);
        }
    }

    private void DrawMissionMenuDrawer(Canvas canvas, float w, float h, float d)
    {
        float mw = MathF.Min(w * 0.72f, 520f * d);
        float mh = MathF.Min(h * 0.78f, 320f * d);
        float left = (w - mw) * 0.5f;
        float top = (h - mh) * 0.5f;
        _menuRect.Set(left, top, left + mw, top + mh);

        canvas.DrawRoundRect(_menuRect, 10f * d, 10f * d, _panelBgPaint);
        canvas.DrawRoundRect(_menuRect, 10f * d, 10f * d, _brassBorderPaint);

        canvas.DrawText("IRON DEPTH — PATROL ORDERS", _menuRect.CenterX(), top + 22f * d, _textPaint);

        // Left column: 5 Curated Missions
        float colLeft = left + 14f * d;
        float colW = mw * 0.52f;
        float rowTop = top + 34f * d;
        float rowH = 38f * d;
        float gap = 6f * d;

        for (int i = 0; i < 5; i++)
        {
            int missionId = i + 1;
            bool isCurrent = !_snap.IsFreePlay && _snap.MissionId == missionId;
            ButtonId bid = (ButtonId)((int)ButtonId.Mission1 + i);
            AddButton(bid, colLeft, rowTop, colLeft + colW, rowTop + rowH, MissionLabels[i], active: isCurrent);
            rowTop += rowH + gap;
        }

        // Right column: Free Play Generator & Close
        float fpLeft = colLeft + colW + 14f * d;
        float fpW = _menuRect.Right - 14f * d - fpLeft;
        float fpTop = top + 38f * d;

        canvas.DrawText("FREE PLAY PATROL", fpLeft + fpW * 0.5f, fpTop + 12f * d, _textSmallPaint);
        fpTop += 22f * d;

        float halfW = (fpW - 6f * d) * 0.5f;
        AddButton(ButtonId.FreePlayDiffDown, fpLeft, fpTop, fpLeft + halfW, fpTop + 34f * d, "DIFF -");
        AddButton(ButtonId.FreePlayDiffUp, fpLeft + halfW + 6f * d, fpTop, fpLeft + fpW, fpTop + 34f * d, "DIFF +");
        fpTop += 42f * d;

        int diffLen = FormatDifficultyLabel(_textBuf, _freePlayDifficulty);
        canvas.DrawText(_textBuf, 0, diffLen, fpLeft + fpW * 0.5f, fpTop + 10f * d, _textPaint);
        fpTop += 20f * d;

        string todLabel = TimeOfDayNames[_freePlayTimeIndex + 1];
        AddButton(ButtonId.FreePlayTimeCycle, fpLeft, fpTop, fpLeft + fpW, fpTop + 34f * d, todLabel);
        fpTop += 42f * d;

        AddButton(ButtonId.FreePlayLaunch, fpLeft, fpTop, fpLeft + fpW, fpTop + 38f * d, "LAUNCH FREE PLAY", active: true);
        fpTop += 46f * d;

        AddButton(ButtonId.CloseMenu, fpLeft, fpTop, fpLeft + fpW, fpTop + 34f * d, "RESUME");
    }

    private void DrawOutcomeBanner(Canvas canvas, float w, float h, float d)
    {
        float bw = MathF.Min(w * 0.56f, 380f * d);
        float bh = 148f * d;
        float left = (w - bw) * 0.5f;
        float top = (h - bh) * 0.5f;
        _scratchRect.Set(left, top, left + bw, top + bh);

        canvas.DrawRoundRect(_scratchRect, 10f * d, 10f * d, _panelBgPaint);
        canvas.DrawRoundRect(_scratchRect, 10f * d, 10f * d, _snap.Outcome == MissionOutcome.Victory ? _brassBorderPaint : _dangerBorderPaint);

        string title = _snap.Outcome switch
        {
            MissionOutcome.Victory => "PATROL VICTORY!",
            MissionOutcome.DefeatHullCrushed => "HULL CRUSHED AT DEPTH",
            _ => "SUBMARINE SUNK",
        };
        canvas.DrawText(title, _scratchRect.CenterX(), top + 30f * d, _textAlertPaint);

        int len = FormatOutcomeSummary(_textBuf, in _snap);
        canvas.DrawText(_textBuf, 0, len, _scratchRect.CenterX(), top + 60f * d, _textPaint);

        float btnW = (bw - 36f * d) * 0.5f;
        float btnTop = top + bh - 48f * d;
        AddButton(ButtonId.RestartMission, left + 12f * d, btnTop, left + 12f * d + btnW, btnTop + 36f * d, "RETRY");

        bool hasNext = !_snap.IsFreePlay && _snap.MissionId >= 1 && _snap.MissionId < 5;
        AddButton(
            ButtonId.NextMission,
            left + 24f * d + btnW, btnTop, left + bw - 12f * d, btnTop + 36f * d,
            hasNext ? "NEXT MISSION" : "MISSIONS",
            active: _snap.Outcome == MissionOutcome.Victory);
    }

    // -------------------------------------------------------------------------
    // Button Registry & Touch Dispatch
    // -------------------------------------------------------------------------

    private void AddButton(
        ButtonId id,
        float left,
        float top,
        float right,
        float bottom,
        string label,
        bool active = false,
        bool danger = false,
        bool disabled = false)
    {
        if (_buttonCount >= MaxButtons)
        {
            return;
        }

        _buttons[_buttonCount++] = new HudButton
        {
            Id = id,
            Left = left,
            Top = top,
            Right = right,
            Bottom = bottom,
            Label = label,
            Active = active,
            Danger = danger,
            Disabled = disabled,
        };
    }

    private void DrawButton(Canvas canvas, in HudButton btn, float d)
    {
        _scratchRect.Set(btn.Left, btn.Top, btn.Right, btn.Bottom);
        Paint bg = btn.Disabled
            ? _btnDisabledBgPaint
            : (btn.Danger ? _btnDangerBgPaint : (btn.Active ? _btnActiveBgPaint : _btnBgPaint));
        Paint border = btn.Danger ? _dangerBorderPaint : _brassBorderPaint;

        canvas.DrawRoundRect(_scratchRect, 6f * d, 6f * d, bg);
        canvas.DrawRoundRect(_scratchRect, 6f * d, 6f * d, border);

        float textY = _scratchRect.CenterY() + (_textPaint.TextSize * 0.35f);
        canvas.DrawText(btn.Label, _scratchRect.CenterX(), textY, _textPaint);
    }

    private void HandleButtonClick(SimBridgeScript bridge, ButtonId id)
    {
        switch (id)
        {
            case ButtonId.StationHelm: bridge.EnqueueSelectStation(ControlStation.Helm); break;
            case ButtonId.StationPeriscope: bridge.EnqueueSelectStation(ControlStation.Periscope); break;
            case ButtonId.StationHydrophone: bridge.EnqueueSelectStation(ControlStation.Hydrophone); break;
            case ButtonId.StationDeckGun: bridge.EnqueueSelectStation(ControlStation.DeckGun); break;
            case ButtonId.CrashDive: bridge.EnqueueCrashDive(); break;
            case ButtonId.CycleTime: bridge.EnqueueCycleTimeCompression(); break;
            case ButtonId.TogglePlot: _showPlot = !_showPlot; break;
            case ButtonId.ToggleMenu: _showMenu = !_showMenu; break;
            case ButtonId.CloseMenu: _showMenu = false; break;

            case ButtonId.Depth0: bridge.EnqueueSetTargetDepth(0f); break;
            case ButtonId.Depth50: bridge.EnqueueSetTargetDepth(50f); break;
            case ButtonId.Depth150: bridge.EnqueueSetTargetDepth(150f); break;
            case ButtonId.Depth300: bridge.EnqueueSetTargetDepth(300f); break;
            case ButtonId.Depth450: bridge.EnqueueSetTargetDepth(450f); break;

            case ButtonId.RudderM30: bridge.EnqueueSetRudder(-30f); break;
            case ButtonId.RudderM10: bridge.EnqueueSetRudder(-10f); break;
            case ButtonId.Rudder0: bridge.EnqueueSetRudder(0f); break;
            case ButtonId.RudderP10: bridge.EnqueueSetRudder(10f); break;
            case ButtonId.RudderP30: bridge.EnqueueSetRudder(30f); break;

            case ButtonId.TelegraphStop: bridge.EnqueueSetTelegraph(TelegraphOrder.Stop); break;
            case ButtonId.TelegraphSilent: bridge.EnqueueSetTelegraph(TelegraphOrder.Silent); break;
            case ButtonId.TelegraphOneThird: bridge.EnqueueSetTelegraph(TelegraphOrder.AheadOneThird); break;
            case ButtonId.TelegraphTwoThirds: bridge.EnqueueSetTelegraph(TelegraphOrder.AheadTwoThirds); break;
            case ButtonId.TelegraphFull: bridge.EnqueueSetTelegraph(TelegraphOrder.AheadFull); break;
            case ButtonId.TelegraphFlank: bridge.EnqueueSetTelegraph(TelegraphOrder.Flank); break;

            case ButtonId.BlowDecoy: bridge.EnqueueBlowDecoy(); break;
            case ButtonId.EmergencyRepair: bridge.EnqueueEmergencyRepair(); break;

            case ButtonId.PeriscopeToggleMast: bridge.EnqueueTogglePeriscope(); break;
            case ButtonId.PeriscopeZoom: bridge.EnqueueTogglePeriscopeZoom(); break;
            case ButtonId.PeriscopeLock: bridge.EnqueueLockPeriscopeTarget(); break;
            case ButtonId.TorpTypeSteam: bridge.EnqueueSelectTorpedoType(TorpedoType.Steam); break;
            case ButtonId.TorpTypeElectric: bridge.EnqueueSelectTorpedoType(TorpedoType.Electric); break;
            case ButtonId.TorpTypeAcoustic: bridge.EnqueueSelectTorpedoType(TorpedoType.AcousticHoming); break;
            case ButtonId.Tube0: bridge.EnqueueTubeAction(0); break;
            case ButtonId.Tube1: bridge.EnqueueTubeAction(1); break;
            case ButtonId.Tube2: bridge.EnqueueTubeAction(2); break;
            case ButtonId.Tube3: bridge.EnqueueTubeAction(3); break;
            case ButtonId.FireSalvo: bridge.EnqueueFireSalvo(); break;

            case ButtonId.ActivePing: bridge.EnqueueActiveSonarPing(); break;

            case ButtonId.DeckGunElevDown: bridge.EnqueueAdjustDeckGunElevation(-2f); break;
            case ButtonId.DeckGunElevUp: bridge.EnqueueAdjustDeckGunElevation(2f); break;
            case ButtonId.FireDeckGun: bridge.EnqueueFireDeckGun(); break;

            case ButtonId.Mission1: bridge.EnqueueLoadCuratedMission(1); _showMenu = false; break;
            case ButtonId.Mission2: bridge.EnqueueLoadCuratedMission(2); _showMenu = false; break;
            case ButtonId.Mission3: bridge.EnqueueLoadCuratedMission(3); _showMenu = false; break;
            case ButtonId.Mission4: bridge.EnqueueLoadCuratedMission(4); _showMenu = false; break;
            case ButtonId.Mission5: bridge.EnqueueLoadCuratedMission(5); _showMenu = false; break;

            case ButtonId.FreePlayDiffDown: _freePlayDifficulty = Math.Max(1, _freePlayDifficulty - 1); break;
            case ButtonId.FreePlayDiffUp: _freePlayDifficulty = Math.Min(5, _freePlayDifficulty + 1); break;
            case ButtonId.FreePlayTimeCycle: _freePlayTimeIndex = _freePlayTimeIndex >= 3 ? -1 : _freePlayTimeIndex + 1; break;
            case ButtonId.FreePlayLaunch:
                bridge.EnqueueStartFreePlay(_freePlayDifficulty, _freePlayTimeIndex);
                _showMenu = false;
                break;

            case ButtonId.RestartMission:
                bridge.EnqueueRestartMission();
                break;

            case ButtonId.NextMission:
                if (!_snap.IsFreePlay && _snap.MissionId >= 1 && _snap.MissionId < 5)
                {
                    bridge.EnqueueLoadCuratedMission(_snap.MissionId + 1);
                }
                else
                {
                    _showMenu = true;
                }

                break;
        }
    }

    private void UpdateWheelBearing(SimBridgeScript bridge, float x, float y)
    {
        float dx = x - _wheelCenterX;
        float dy = y - _wheelCenterY;
        float deg = MathF.Atan2(dx, -dy) * RadToDeg;
        if (deg < 0f)
        {
            deg += 360f;
        }

        bridge.EnqueueSetHydrophoneBearing(deg);
    }

    // -------------------------------------------------------------------------
    // Zero-Allocation String / Char[] Formatters
    // -------------------------------------------------------------------------

    private static string FormatTubeLabel(int num, TubeStatus status) => (num, status) switch
    {
        (1, TubeStatus.Empty) => "T1 LOAD",
        (1, TubeStatus.Loading) => "T1 ...",
        (1, TubeStatus.LoadedDry) => "T1 FLOOD",
        (1, TubeStatus.Flooding) => "T1 FLD..",
        (1, TubeStatus.Ready) => "T1 FIRE",

        (2, TubeStatus.Empty) => "T2 LOAD",
        (2, TubeStatus.Loading) => "T2 ...",
        (2, TubeStatus.LoadedDry) => "T2 FLOOD",
        (2, TubeStatus.Flooding) => "T2 FLD..",
        (2, TubeStatus.Ready) => "T2 FIRE",

        (3, TubeStatus.Empty) => "T3 LOAD",
        (3, TubeStatus.Loading) => "T3 ...",
        (3, TubeStatus.LoadedDry) => "T3 FLOOD",
        (3, TubeStatus.Flooding) => "T3 FLD..",
        (3, TubeStatus.Ready) => "T3 FIRE",

        (4, TubeStatus.Empty) => "T4 LOAD",
        (4, TubeStatus.Loading) => "T4 ...",
        (4, TubeStatus.LoadedDry) => "T4 FLOOD",
        (4, TubeStatus.Flooding) => "T4 FLD..",
        (4, TubeStatus.Ready) => "T4 FIRE",
        _ => "TUBE",
    };

    private static int FormatTelemetryLine1(char[] buf, in HudSnapshot s)
    {
        int p = WriteLit(buf, 0, "DEP ");
        p = WriteInt(buf, p, (int)MathF.Round(s.DepthFeet));
        p = WriteLit(buf, p, "ft  HDG ");
        p = WriteInt(buf, p, (int)MathF.Round(s.SubHeadingDeg));
        p = WriteLit(buf, p, "  SPD ");
        p = WriteInt(buf, p, (int)MathF.Round(s.SubSpeedKnots));
        p = WriteLit(buf, p, "kt  HULL ");
        p = WriteInt(buf, p, (int)MathF.Round(s.HullIntegrity));
        p = WriteLit(buf, p, "%");
        return p;
    }

    private static int FormatTelemetryLine2(char[] buf, in HudSnapshot s)
    {
        int p = WriteLit(buf, 0, "BAT ");
        p = WriteInt(buf, p, (int)MathF.Round(s.BatteryPercent));
        p = WriteLit(buf, p, "%  AIR ");
        p = WriteInt(buf, p, (int)MathF.Round(s.AirPercent));
        p = WriteLit(buf, p, "%  TONS ");
        p = WriteInt(buf, p, (int)MathF.Round(s.SunkTargetTonnage));
        p = WriteLit(buf, p, "/");
        p = WriteInt(buf, p, (int)MathF.Round(s.TargetTonnageRequired));
        return p;
    }

    private static int FormatPeriscopeTdcReadout(char[] buf, in HudSnapshot s)
    {
        int p = WriteLit(buf, 0, "BRG ");
        p = WriteInt(buf, p, (int)MathF.Round(s.PeriscopeBearingDeg));
        if (s.HasTdcLock)
        {
            p = WriteLit(buf, p, "  |  RNG ");
            p = WriteInt(buf, p, (int)MathF.Round(s.LockedShipRangeMeters));
            p = WriteLit(buf, p, "m  TDC ");
            p = WriteInt(buf, p, (int)MathF.Round(s.TdcSolution.ConvergencePercent));
            p = WriteLit(buf, p, "%");
        }
        else
        {
            p = WriteLit(buf, p, "  |  TAP TARGET TO LOCK TDC");
        }

        return p;
    }

    private static int FormatHydrophoneReadout(char[] buf, in HudSnapshot s)
    {
        int p = WriteLit(buf, 0, "HYDRO ");
        p = WriteInt(buf, p, (int)MathF.Round(s.HydrophoneBearingDeg));
        if (s.HasLoudestContact)
        {
            p = WriteLit(buf, p, "  |  PEAK ");
            p = WriteInt(buf, p, (int)MathF.Round(s.LoudestPerceivedDb));
            p = WriteLit(buf, p, "dB @ ");
            p = WriteInt(buf, p, (int)MathF.Round(s.LoudestBearingDeg));
        }

        return p;
    }

    private static int FormatDeckGunReadout(char[] buf, in HudSnapshot s)
    {
        int p = WriteLit(buf, 0, "EL ");
        p = WriteInt(buf, p, (int)MathF.Round(s.DeckGunElevationDeg));
        p = WriteLit(buf, p, "  RNG ");
        p = WriteInt(buf, p, (int)MathF.Round(s.DeckGunEstimatedRangeMeters));
        p = WriteLit(buf, p, "m");
        return p;
    }

    private static int FormatDifficultyLabel(char[] buf, int diff)
    {
        int p = WriteLit(buf, 0, "DIFFICULTY: ");
        return WriteInt(buf, p, diff);
    }

    private static int FormatOutcomeSummary(char[] buf, in HudSnapshot s)
    {
        int p = WriteLit(buf, 0, "SUNK ");
        p = WriteInt(buf, p, (int)MathF.Round(s.SunkTargetTonnage));
        p = WriteLit(buf, p, " / ");
        p = WriteInt(buf, p, (int)MathF.Round(s.TargetTonnageRequired));
        p = WriteLit(buf, p, " TONS");
        return p;
    }

    private static int WriteLit(char[] buf, int offset, ReadOnlySpan<char> lit)
    {
        int copy = Math.Min(lit.Length, buf.Length - offset);
        lit.Slice(0, copy).CopyTo(buf.AsSpan(offset));
        return offset + copy;
    }

    private static int WriteInt(char[] buf, int offset, int value)
    {
        if (value.TryFormat(buf.AsSpan(offset), out int written))
        {
            return offset + written;
        }

        return offset;
    }
}
