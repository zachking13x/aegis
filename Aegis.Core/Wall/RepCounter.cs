using System.Text.RegularExpressions;

namespace Aegis.Core.Wall;

public enum Exercise { Squat, Pushup, Curl, JumpingJack }

/// <summary>One camera pose: MediaPipe's 33 body landmarks, normalized image coords + visibility.</summary>
public sealed record PoseFrame(IReadOnlyList<(float X, float Y, float V)> Points)
{
    public const int Nose = 0, LShoulder = 11, RShoulder = 12, LElbow = 13, RElbow = 14, LWrist = 15, RWrist = 16,
        LHip = 23, RHip = 24, LKnee = 25, RKnee = 26, LAnkle = 27, RAnkle = 28;
}

/// <summary>
/// Counts reps from the camera for the workout scene. Each exercise is a joint angle (or a pose) that has to go
/// fully DOWN and fully back UP to count — a hysteresis band, so a wobble at the bottom isn't five squats and a
/// half rep isn't one. Uses whichever body side the camera sees better.
/// </summary>
public sealed class RepCounter(Exercise exercise)
{
    private bool _down;
    private double? _smooth;

    public Exercise Exercise => exercise;
    public int Count { get; private set; }

    // (down threshold, up threshold) in degrees for the angle exercises.
    private (double Down, double Up) Band => exercise switch
    {
        Exercise.Squat => (100, 160),    // knee angle
        Exercise.Pushup => (95, 155),    // elbow angle
        Exercise.Curl => (55, 145),      // elbow angle: curled = "down" phase
        _ => (0, 0),
    };

    /// <summary>Feed one frame; true when it completed a rep.</summary>
    public bool Feed(PoseFrame f)
    {
        if (f.Points.Count < 33) return false;
        if (exercise == Exercise.JumpingJack) return FeedJack(f);

        var angle = exercise == Exercise.Squat
            ? BestSide(f, (PoseFrame.LHip, PoseFrame.LKnee, PoseFrame.LAnkle), (PoseFrame.RHip, PoseFrame.RKnee, PoseFrame.RAnkle))
            : BestSide(f, (PoseFrame.LShoulder, PoseFrame.LElbow, PoseFrame.LWrist), (PoseFrame.RShoulder, PoseFrame.RElbow, PoseFrame.RWrist));
        if (angle is not { } a) return false;
        _smooth = _smooth is { } s ? s * 0.5 + a * 0.5 : a;   // light smoothing: landmarks jitter a few degrees

        var (down, up) = Band;
        if (!_down && _smooth < down) _down = true;
        else if (_down && _smooth > up) { _down = false; Count++; return true; }
        return false;
    }

    private bool FeedJack(PoseFrame f)
    {
        var p = f.Points;
        if (p[PoseFrame.LWrist].V < 0.5 || p[PoseFrame.RWrist].V < 0.5 || p[PoseFrame.LAnkle].V < 0.5 || p[PoseFrame.RAnkle].V < 0.5) return false;
        var hipWidth = Math.Abs(p[PoseFrame.LHip].X - p[PoseFrame.RHip].X);
        var handsUp = p[PoseFrame.LWrist].Y < p[PoseFrame.Nose].Y && p[PoseFrame.RWrist].Y < p[PoseFrame.Nose].Y;
        var feetWide = Math.Abs(p[PoseFrame.LAnkle].X - p[PoseFrame.RAnkle].X) > hipWidth * 1.6;
        var handsDown = p[PoseFrame.LWrist].Y > p[PoseFrame.LShoulder].Y && p[PoseFrame.RWrist].Y > p[PoseFrame.RShoulder].Y;
        if (!_down && handsUp && feetWide) _down = true;              // "open"
        else if (_down && handsDown) { _down = false; Count++; return true; }
        return false;
    }

    private static double? BestSide(PoseFrame f, (int A, int B, int C) left, (int A, int B, int C) right)
    {
        double Vis((int A, int B, int C) s) => Math.Min(f.Points[s.A].V, Math.Min(f.Points[s.B].V, f.Points[s.C].V));
        var side = Vis(left) >= Vis(right) ? left : right;
        return Vis(side) < 0.5 ? null : Angle(f.Points[side.A], f.Points[side.B], f.Points[side.C]);
    }

    /// <summary>The angle at b (degrees) between b→a and b→c.</summary>
    public static double Angle((float X, float Y, float V) a, (float X, float Y, float V) b, (float X, float Y, float V) c)
    {
        double ux = a.X - b.X, uy = a.Y - b.Y, vx = c.X - b.X, vy = c.Y - b.Y;
        var d = Math.Sqrt(ux * ux + uy * uy) * Math.Sqrt(vx * vx + vy * vy);
        return d < 1e-9 ? 180 : Math.Acos(Math.Clamp((ux * vx + uy * vy) / d, -1, 1)) * 180 / Math.PI;
    }

    // ---- reading a workout step ----
    private static readonly (Regex Word, Exercise Ex)[] Words =
    [
        (new(@"\bsquats?\b", RegexOptions.IgnoreCase), Exercise.Squat),
        (new(@"\bpush[- ]?ups?\b|\bpress[- ]?ups?\b", RegexOptions.IgnoreCase), Exercise.Pushup),
        (new(@"\b(bicep |biceps |hammer )?curls?\b", RegexOptions.IgnoreCase), Exercise.Curl),
        (new(@"\bjumping[- ]jacks?\b|\bstar jumps?\b", RegexOptions.IgnoreCase), Exercise.JumpingJack),
    ];

    /// <summary>"Do 15 squats" → Squat. Null when the step isn't a countable exercise (a plank, a stretch).</summary>
    public static Exercise? ExerciseIn(string step) => Words.FirstOrDefault(w => w.Word.IsMatch(step)) is { Word: not null } hit ? hit.Ex : null;

    /// <summary>"15 squats" / "squats x 15" / "15 reps" → 15.</summary>
    public static int? TargetIn(string step)
    {
        var m = Regex.Match(step, @"(?<n>\d{1,3})\s*(x\s*)?(reps?\b|squats?|push[- ]?ups?|press[- ]?ups?|(bicep |hammer )?curls?|jumping[- ]jacks?|star jumps?)", RegexOptions.IgnoreCase);
        if (!m.Success) m = Regex.Match(step, @"\bx\s*(?<n>\d{1,3})\b", RegexOptions.IgnoreCase);
        return m.Success && int.TryParse(m.Groups["n"].Value, out var n) && n > 0 ? n : null;
    }
}
