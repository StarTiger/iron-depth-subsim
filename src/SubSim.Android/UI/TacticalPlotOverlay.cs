using Android.Graphics;
using SubSim.Android.Scripts;
using SubSim.Core.Ships;
using NumVec2 = System.Numerics.Vector2;
using AndroidPath = Android.Graphics.Path;
using AndroidColor = Android.Graphics.Color;

namespace SubSim.Android.UI;

/// <summary>
/// Strictly zero-allocation 2D WWII tactical plotting chart renderer layered over the Android Canvas.
/// Renders range rings, escape-zone boundary, passive hydrophone bearing-uncertainty cones,
/// active sonar echoes, last-known convoy tracks, torpedo vectors, and decoy slicks.
/// </summary>
public sealed class TacticalPlotOverlay
{
    private const float MaxPlotRangeMeters = 5200f;
    private const float DegToRad = MathF.PI / 180f;

    private readonly Paint _bgPaint;
    private readonly Paint _borderPaint;
    private readonly Paint _gridPaint;
    private readonly Paint _escapePaint;
    private readonly Paint _conePaint;
    private readonly Paint _trackPaint;
    private readonly Paint _merchantPaint;
    private readonly Paint _destroyerPaint;
    private readonly Paint _sinkingPaint;
    private readonly Paint _subPaint;
    private readonly Paint _bearingLinePaint;
    private readonly Paint _torpSteamPaint;
    private readonly Paint _torpElecPaint;
    private readonly Paint _torpAcousticPaint;
    private readonly Paint _decoyPaint;
    private readonly Paint _echoPaint;
    private readonly Paint _labelPaint;
    private readonly AndroidPath _conePath = new();
    private readonly RectF _ovalRect = new();
    private readonly char[] _textBuf = new char[48];

    public TacticalPlotOverlay(float density)
    {
        float d = MathF.Max(1f, density);

        _bgPaint = new Paint(PaintFlags.AntiAlias)
        {
            Color = AndroidColor.Argb(228, 10, 22, 18),
        };
        _bgPaint.SetStyle(Paint.Style.Fill);

        _borderPaint = new Paint(PaintFlags.AntiAlias)
        {
            Color = AndroidColor.Argb(230, 184, 146, 76),
            StrokeWidth = 2.2f * d,
        };
        _borderPaint.SetStyle(Paint.Style.Stroke);

        _gridPaint = new Paint(PaintFlags.AntiAlias)
        {
            Color = AndroidColor.Argb(75, 110, 175, 140),
            StrokeWidth = 1.0f * d,
        };
        _gridPaint.SetStyle(Paint.Style.Stroke);

        _escapePaint = new Paint(PaintFlags.AntiAlias)
        {
            Color = AndroidColor.Argb(180, 74, 210, 128),
            StrokeWidth = 1.8f * d,
        };
        _escapePaint.SetStyle(Paint.Style.Stroke);
        _escapePaint.SetPathEffect(new DashPathEffect([10f * d, 6f * d], 0f));

        _conePaint = new Paint(PaintFlags.AntiAlias)
        {
            Color = AndroidColor.Argb(48, 240, 180, 60),
        };
        _conePaint.SetStyle(Paint.Style.Fill);

        _trackPaint = new Paint(PaintFlags.AntiAlias)
        {
            Color = AndroidColor.Argb(130, 210, 195, 140),
            StrokeWidth = 1.3f * d,
        };
        _trackPaint.SetStyle(Paint.Style.Stroke);
        _trackPaint.SetPathEffect(new DashPathEffect([4f * d, 4f * d], 0f));

        _merchantPaint = new Paint(PaintFlags.AntiAlias)
        {
            Color = AndroidColor.Argb(245, 244, 206, 112),
            StrokeWidth = 1.6f * d,
        };
        _merchantPaint.SetStyle(Paint.Style.FillAndStroke);

        _destroyerPaint = new Paint(PaintFlags.AntiAlias)
        {
            Color = AndroidColor.Argb(250, 240, 78, 66),
            StrokeWidth = 1.8f * d,
        };
        _destroyerPaint.SetStyle(Paint.Style.FillAndStroke);

        _sinkingPaint = new Paint(PaintFlags.AntiAlias)
        {
            Color = AndroidColor.Argb(215, 255, 136, 48),
            StrokeWidth = 1.5f * d,
        };
        _sinkingPaint.SetStyle(Paint.Style.Stroke);

        _subPaint = new Paint(PaintFlags.AntiAlias)
        {
            Color = AndroidColor.Argb(255, 96, 232, 200),
            StrokeWidth = 2.0f * d,
        };
        _subPaint.SetStyle(Paint.Style.FillAndStroke);

        _bearingLinePaint = new Paint(PaintFlags.AntiAlias)
        {
            Color = AndroidColor.Argb(140, 110, 235, 200),
            StrokeWidth = 1.2f * d,
        };
        _bearingLinePaint.SetStyle(Paint.Style.Stroke);

        _torpSteamPaint = new Paint(PaintFlags.AntiAlias)
        {
            Color = AndroidColor.Argb(240, 235, 250, 255),
            StrokeWidth = 2.0f * d,
        };

        _torpElecPaint = new Paint(PaintFlags.AntiAlias)
        {
            Color = AndroidColor.Argb(230, 102, 194, 255),
            StrokeWidth = 2.0f * d,
        };

        _torpAcousticPaint = new Paint(PaintFlags.AntiAlias)
        {
            Color = AndroidColor.Argb(240, 112, 245, 146),
            StrokeWidth = 2.0f * d,
        };

        _decoyPaint = new Paint(PaintFlags.AntiAlias)
        {
            Color = AndroidColor.Argb(185, 224, 162, 68),
            StrokeWidth = 1.6f * d,
        };
        _decoyPaint.SetStyle(Paint.Style.Stroke);

        _echoPaint = new Paint(PaintFlags.AntiAlias)
        {
            Color = AndroidColor.Argb(220, 82, 255, 198),
            StrokeWidth = 1.6f * d,
        };
        _echoPaint.SetStyle(Paint.Style.Stroke);

        _labelPaint = new Paint(PaintFlags.AntiAlias)
        {
            Color = AndroidColor.Argb(220, 214, 222, 196),
            TextSize = 11f * d,
            TextAlign = Paint.Align.Center,
        };
    }

    /// <summary>
    /// Draws the complete 2D tactical plotting chart inside <paramref name="bounds"/> with zero heap allocations.
    /// </summary>
    public void Draw(
        Canvas canvas,
        RectF bounds,
        float density,
        in HudSnapshot snap,
        ReadOnlySpan<TacticalContact> contacts,
        ReadOnlySpan<TacticalTorpedo> torpedoes,
        ReadOnlySpan<TacticalDecoy> decoys,
        ReadOnlySpan<TacticalSonarEcho> echoes)
    {
        float d = MathF.Max(1f, density);
        float cx = bounds.CenterX();
        float cy = bounds.CenterY();
        float radius = MathF.Min(bounds.Width(), bounds.Height()) * 0.44f;
        float metersToPx = radius / MaxPlotRangeMeters;

        // Background panel
        canvas.DrawRoundRect(bounds, 10f * d, 10f * d, _bgPaint);
        canvas.DrawRoundRect(bounds, 10f * d, 10f * d, _borderPaint);

        // Clip to plot panel
        canvas.Save();
        canvas.ClipRect(bounds);

        // 1. Concentric range rings (1 km, 2 km, 3 km, 4 km, 5 km)
        for (int km = 1; km <= 5; km++)
        {
            float r = km * 1000f * metersToPx;
            canvas.DrawCircle(cx, cy, r, _gridPaint);
        }

        // Crosshairs & cardinal compass labels
        canvas.DrawLine(cx - radius, cy, cx + radius, cy, _gridPaint);
        canvas.DrawLine(cx, cy - radius, cx, cy + radius, _gridPaint);
        canvas.DrawText("N", cx, cy - radius - 4f * d, _labelPaint);
        canvas.DrawText("S", cx, cy + radius + 12f * d, _labelPaint);
        canvas.DrawText("E", cx + radius + 10f * d, cy + 4f * d, _labelPaint);
        canvas.DrawText("W", cx - radius - 10f * d, cy + 4f * d, _labelPaint);

        // 2. Escape zone boundary centered on ConvoyOrigin
        float escX = cx + (snap.ConvoyOrigin.X - snap.SubPosition.X) * metersToPx;
        float escY = cy - (snap.ConvoyOrigin.Y - snap.SubPosition.Y) * metersToPx;
        float escR = snap.EscapeRadiusMeters * metersToPx;
        canvas.DrawCircle(escX, escY, escR, _escapePaint);

        // 3. Bearing-uncertainty cones for passive contacts & convoy tracks + ship icons
        for (int i = 0; i < contacts.Length; i++)
        {
            TacticalContact c = contacts[i];
            if (c.IsSunk)
            {
                continue;
            }

            // Draw passive bearing-uncertainty wedge from submarine
            if (c.PerceivedDb > 12f && !c.VisuallySpotted)
            {
                float halfAngle = Math.Clamp(c.UncertaintyHalfAngleDeg, 4f, 24f);
                float startCanvasDeg = c.BearingDeg - 90f - halfAngle;
                _ovalRect.Set(cx - radius, cy - radius, cx + radius, cy + radius);
                _conePath.Reset();
                _conePath.MoveTo(cx, cy);
                _conePath.ArcTo(_ovalRect, startCanvasDeg, halfAngle * 2f);
                _conePath.Close();
                canvas.DrawPath(_conePath, _conePaint);
            }

            // Draw last-known track history
            if (c.TrackPointCount >= 2)
            {
                DrawTrackSegment(canvas, cx, cy, metersToPx, snap.SubPosition, c.Track0, c.Track1);
                if (c.TrackPointCount >= 3)
                {
                    DrawTrackSegment(canvas, cx, cy, metersToPx, snap.SubPosition, c.Track1, c.Track2);
                }

                if (c.TrackPointCount >= 4)
                {
                    DrawTrackSegment(canvas, cx, cy, metersToPx, snap.SubPosition, c.Track2, c.Track3);
                }
            }

            // Ship position marker (spotted visually or strong acoustic/track fix)
            if (c.VisuallySpotted || c.PerceivedDb >= 25f || c.IsSinking)
            {
                float sx = cx + (c.Position.X - snap.SubPosition.X) * metersToPx;
                float sy = cy - (c.Position.Y - snap.SubPosition.Y) * metersToPx;

                bool isEscort = c.Class is ShipClass.NavalDestroyer or ShipClass.Corvette;
                Paint p = c.IsSinking ? _sinkingPaint : (isEscort ? _destroyerPaint : _merchantPaint);

                float headingRad = c.HeadingDeg * DegToRad;
                float vx = MathF.Sin(headingRad) * 10f * d;
                float vy = -MathF.Cos(headingRad) * 10f * d;

                if (isEscort)
                {
                    // Diamond for destroyer/corvette
                    float sz = 5.5f * d;
                    canvas.DrawLine(sx, sy - sz, sx + sz, sy, p);
                    canvas.DrawLine(sx + sz, sy, sx, sy + sz, p);
                    canvas.DrawLine(sx, sy + sz, sx - sz, sy, p);
                    canvas.DrawLine(sx - sz, sy, sx, sy - sz, p);

                    // Alert ring when actively hunting
                    if (c.AiState is DestroyerAiState.AttackRun or DestroyerAiState.ActiveSearch)
                    {
                        canvas.DrawCircle(sx, sy, 10f * d, _sinkingPaint);
                    }
                }
                else
                {
                    // Rectangle / dot for merchant/tanker/transport
                    float sz = 4.2f * d;
                    canvas.DrawRect(sx - sz, sy - sz, sx + sz, sy + sz, p);
                }

                // Velocity heading tick
                canvas.DrawLine(sx, sy, sx + vx, sy + vy, p);
            }
        }

        // 4. Active sonar echo blips
        for (int i = 0; i < echoes.Length; i++)
        {
            TacticalSonarEcho e = echoes[i];
            float ex = cx + (e.Position.X - snap.SubPosition.X) * metersToPx;
            float ey = cy - (e.Position.Y - snap.SubPosition.Y) * metersToPx;
            int alpha = (int)Math.Clamp((1f - e.AgeSeconds / 14f) * 230f, 30f, 230f);
            _echoPaint.Alpha = alpha;
            canvas.DrawCircle(ex, ey, 6.5f * d, _echoPaint);
        }

        // 5. Decoy slicks (Debris + Oil + Air)
        for (int i = 0; i < decoys.Length; i++)
        {
            TacticalDecoy dec = decoys[i];
            float dx = cx + (dec.Position.X - snap.SubPosition.X) * metersToPx;
            float dy = cy - (dec.Position.Y - snap.SubPosition.Y) * metersToPx;
            canvas.DrawCircle(dx, dy, 6f * d, _decoyPaint);
            canvas.DrawCircle(dx, dy, 10f * d, _decoyPaint);
        }

        // 6. Active torpedo vectors
        for (int i = 0; i < torpedoes.Length; i++)
        {
            TacticalTorpedo t = torpedoes[i];
            float tx = cx + (t.Position.X - snap.SubPosition.X) * metersToPx;
            float ty = cy - (t.Position.Y - snap.SubPosition.Y) * metersToPx;
            float rad = t.HeadingDeg * DegToRad;
            float len = 14f * d;
            Paint tp = t.Type switch
            {
                Core.Weapons.TorpedoType.Steam => _torpSteamPaint,
                Core.Weapons.TorpedoType.Electric => _torpElecPaint,
                _ => _torpAcousticPaint,
            };
            canvas.DrawLine(tx - MathF.Sin(rad) * len, ty + MathF.Cos(rad) * len, tx + MathF.Sin(rad) * 5f * d, ty - MathF.Cos(rad) * 5f * d, tp);
            canvas.DrawCircle(tx, ty, 2.8f * d, tp);
        }

        // 7. Submarine symbol & sensor bearing line at chart center
        float sensorBearing = snap.CurrentStation == Core.Submarine.ControlStation.Hydrophone
            ? snap.HydrophoneBearingDeg
            : (snap.CurrentStation == Core.Submarine.ControlStation.DeckGun ? snap.DeckGunBearingDeg : snap.PeriscopeBearingDeg);
        float sensorRad = sensorBearing * DegToRad;
        canvas.DrawLine(cx, cy, cx + MathF.Sin(sensorRad) * radius, cy - MathF.Cos(sensorRad) * radius, _bearingLinePaint);

        float subRad = snap.SubHeadingDeg * DegToRad;
        float subFx = MathF.Sin(subRad) * 9f * d;
        float subFy = -MathF.Cos(subRad) * 9f * d;
        canvas.DrawLine(cx - subFx * 0.6f, cy - subFy * 0.6f, cx + subFx, cy + subFy, _subPaint);
        canvas.DrawCircle(cx, cy, 4f * d, _subPaint);

        // 8. Title & escape distance footer (zero-alloc char buffer)
        float distFromOrigin = NumVec2.Distance(snap.SubPosition, snap.ConvoyOrigin);
        int footerLen = FormatPlotFooter(_textBuf, distFromOrigin, snap.EscapeRadiusMeters);
        canvas.DrawText(_textBuf, 0, footerLen, cx, bounds.Bottom - 8f * d, _labelPaint);

        canvas.Restore();
    }

    private void DrawTrackSegment(Canvas canvas, float cx, float cy, float metersToPx, NumVec2 subPos, NumVec2 a, NumVec2 b)
    {
        float ax = cx + (a.X - subPos.X) * metersToPx;
        float ay = cy - (a.Y - subPos.Y) * metersToPx;
        float bx = cx + (b.X - subPos.X) * metersToPx;
        float by = cy - (b.Y - subPos.Y) * metersToPx;
        canvas.DrawLine(ax, ay, bx, by, _trackPaint);
    }

    private static int FormatPlotFooter(char[] buf, float distMeters, float escapeRadiusMeters)
    {
        int pos = WriteLiteral(buf, 0, "PLOT 5KM  |  ESC ");
        if (((int)MathF.Round(distMeters)).TryFormat(buf.AsSpan(pos), out int w1))
        {
            pos += w1;
        }

        pos = WriteLiteral(buf, pos, "/");
        if (((int)MathF.Round(escapeRadiusMeters)).TryFormat(buf.AsSpan(pos), out int w2))
        {
            pos += w2;
        }

        pos = WriteLiteral(buf, pos, "m");
        return pos;
    }

    private static int WriteLiteral(char[] buf, int offset, ReadOnlySpan<char> text)
    {
        int copy = Math.Min(text.Length, buf.Length - offset);
        text.Slice(0, copy).CopyTo(buf.AsSpan(offset));
        return offset + copy;
    }
}
