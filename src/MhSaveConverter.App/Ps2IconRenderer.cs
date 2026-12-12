using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Threading;

namespace MhSaveConverter.App;

/// <summary>
/// Loads and animates a PS2 3D save icon (.obj + .png + .anim) inside a WPF Viewport3D.
/// </summary>
internal sealed class Ps2IconRenderer
{
    private readonly MeshGeometry3D _mesh;
    private readonly Point3DCollection _restPositions;
    private readonly AxisAngleRotation3D _rotation;
    private readonly ScaleTransform3D _scale;
    private readonly TranslateTransform3D _bounceTranslate;
    private readonly AnimData? _anim;
    private readonly DispatcherTimer _timer;
    private readonly double _initialAngleDegrees;
    private readonly double _degreesPerSecond;

    private DateTime _phaseStartTime;
    private double _spinStartAngle;

    private Ps2IconRenderer(
        MeshGeometry3D mesh,
        Point3DCollection restPositions,
        AxisAngleRotation3D rotation,
        ScaleTransform3D scale,
        TranslateTransform3D bounceTranslate,
        AnimData? anim,
        double initialAngleDegrees,
        double degreesPerSecond)
    {
        _mesh = mesh;
        _restPositions = restPositions;
        _rotation = rotation;
        _scale = scale;
        _bounceTranslate = bounceTranslate;
        _anim = anim;
        _initialAngleDegrees = initialAngleDegrees;
        _degreesPerSecond = degreesPerSecond;
        _spinStartAngle = initialAngleDegrees;
        _phaseStartTime = DateTime.UtcNow;

        _timer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };
        _timer.Tick += OnTick;
    }

    public static Ps2IconRenderer? TryAttach(
        ModelVisual3D targetVisual,
        string resourceFolder = "Assets",
        bool loadAnim = true,
        double initialAngleDegrees = 0.0,
        double degreesPerSecond = 72.0,
        bool autoStart = false)
    {
        try
        {
            string baseUri = $"pack://application:,,,/{resourceFolder.Trim('/')}";
            var objStream = Application.GetResourceStream(new Uri($"{baseUri}/icon00.ico.obj"))?.Stream;
            var pngStream = Application.GetResourceStream(new Uri($"{baseUri}/icon00.ico.png"))?.Stream;
            var animStream = loadAnim
                ? Application.GetResourceStream(new Uri($"{baseUri}/icon00.ico.anim"))?.Stream
                : null;

            if (objStream is null || pngStream is null)
            {
                return null;
            }

            var mesh = LoadObjMesh(objStream);
            var restPositions = new Point3DCollection(mesh.Positions);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.StreamSource = pngStream;
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.EndInit();
            bitmap.Freeze();

            var material = new DiffuseMaterial(new ImageBrush(bitmap)
            {
                ViewportUnits = BrushMappingMode.Absolute,
                TileMode = TileMode.None
            });

            var model = new GeometryModel3D(mesh, material)
            {
                BackMaterial = material
            };

            var bounds = mesh.Bounds;
            double centerX = bounds.X + bounds.SizeX / 2.0;
            double centerY = bounds.Y + bounds.SizeY / 2.0;
            double centerZ = bounds.Z + bounds.SizeZ / 2.0;

            var scale = new ScaleTransform3D(1, 1, 1);
            var rotation = new AxisAngleRotation3D(new Vector3D(0, 1, 0), initialAngleDegrees);
            var bounceTranslate = new TranslateTransform3D(0, 0, 0);

            var transformGroup = new Transform3DGroup();
            transformGroup.Children.Add(new TranslateTransform3D(-centerX, -centerY, -centerZ));
            transformGroup.Children.Add(scale);
            transformGroup.Children.Add(new RotateTransform3D(rotation));
            transformGroup.Children.Add(bounceTranslate);
            model.Transform = transformGroup;

            targetVisual.Content = model;

            AnimData? anim = animStream is not null ? LoadAnim(animStream) : null;
            var renderer = new Ps2IconRenderer(
                mesh,
                restPositions,
                rotation,
                scale,
                bounceTranslate,
                anim,
                initialAngleDegrees,
                degreesPerSecond);

            if (autoStart)
            {
                renderer._timer.Start();
            }

            return renderer;
        }
        catch
        {
            return null;
        }
    }

    public void BounceAndSpin()
    {
        _spinStartAngle = _rotation.Angle;
        _phaseStartTime = DateTime.UtcNow;
        _bounceTranslate.OffsetY = 0;
        _scale.ScaleX = 1.0;
        _scale.ScaleY = 1.0;
        _scale.ScaleZ = 1.0;
        if (!_timer.IsEnabled)
        {
            _timer.Start();
        }
    }

    public void ResetToIdle()
    {
        _timer.Stop();
        _rotation.Angle = _initialAngleDegrees;
        _spinStartAngle = _initialAngleDegrees;
        _bounceTranslate.OffsetY = 0;
        _scale.ScaleX = 1.0;
        _scale.ScaleY = 1.0;
        _scale.ScaleZ = 1.0;
        _mesh.Positions = new Point3DCollection(_restPositions);
    }

    public void Stop() => _timer.Stop();

    private void OnTick(object? sender, EventArgs e)
    {
        const double bounceDurationSeconds = 0.42;
        double elapsed = (DateTime.UtcNow - _phaseStartTime).TotalSeconds;

        if (elapsed < bounceDurationSeconds)
        {
            double p = elapsed / bounceDurationSeconds;
            double arc = Math.Sin(p * Math.PI);
            _bounceTranslate.OffsetY = arc * 0.65;
            double s = 1.0 + arc * 0.12;
            _scale.ScaleX = s;
            _scale.ScaleY = s;
            _scale.ScaleZ = s;
            _rotation.Angle = _spinStartAngle;
            return;
        }

        _bounceTranslate.OffsetY = 0;
        _scale.ScaleX = 1.0;
        _scale.ScaleY = 1.0;
        _scale.ScaleZ = 1.0;

        double spinElapsed = elapsed - bounceDurationSeconds;
        _rotation.Angle = (_spinStartAngle + spinElapsed * _degreesPerSecond) % 360.0;

        if (_anim is { Frames.Count: > 0 } && _anim.FrameLength > 0)
        {
            // PS2 icon animation runs at ~60 ticks/sec scaled by animSpeed
            double frameTime = (spinElapsed * 30.0 * Math.Max(0.1, _anim.AnimSpeed)) % _anim.FrameLength;
            ApplyMorphFrame(frameTime);
        }
    }

    private void ApplyMorphFrame(double frameTime)
    {
        if (_anim is null)
        {
            return;
        }

        int vertexCount = _mesh.Positions.Count;
        var blended = new double[vertexCount * 3];
        double totalWeight = 0;

        foreach (var frame in _anim.Frames)
        {
            if (frame.VertexData.Length < vertexCount * 3 || frame.Keys.Count == 0)
            {
                continue;
            }

            double weight = EvaluateKeys(frame.Keys, frameTime);
            if (weight <= 0.0001)
            {
                continue;
            }

            totalWeight += weight;
            for (int i = 0; i < blended.Length; i++)
            {
                blended[i] += frame.VertexData[i] * weight;
            }
        }

        if (totalWeight <= 0.0001)
        {
            return;
        }

        var positions = new Point3DCollection(vertexCount);
        for (int i = 0; i < vertexCount; i++)
        {
            // PS2 .anim uses inverted X and Y relative to the exported .obj
            double x = -(blended[i * 3] / totalWeight);
            double y = -(blended[i * 3 + 1] / totalWeight);
            double z = blended[i * 3 + 2] / totalWeight;
            positions.Add(new Point3D(x, y, z));
        }

        _mesh.Positions = positions;
    }

    private static double EvaluateKeys(IReadOnlyList<AnimKey> keys, double time)
    {
        if (keys.Count == 1)
        {
            return keys[0].Value;
        }

        if (time <= keys[0].Time)
        {
            return keys[0].Value;
        }

        for (int i = 0; i < keys.Count - 1; i++)
        {
            var a = keys[i];
            var b = keys[i + 1];
            if (time <= b.Time)
            {
                double span = b.Time - a.Time;
                double t = span > 0 ? (time - a.Time) / span : 0;
                return a.Value + (b.Value - a.Value) * t;
            }
        }

        return keys[^1].Value;
    }

    private static MeshGeometry3D LoadObjMesh(Stream stream)
    {
        var rawVertices = new List<Point3D>();
        var rawUvs = new List<Point>();
        var positions = new Point3DCollection();
        var uvs = new PointCollection();
        var indices = new Int32Collection();

        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith("v ", StringComparison.Ordinal))
            {
                var parts = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 4)
                {
                    rawVertices.Add(new Point3D(
                        double.Parse(parts[1], CultureInfo.InvariantCulture),
                        double.Parse(parts[2], CultureInfo.InvariantCulture),
                        double.Parse(parts[3], CultureInfo.InvariantCulture)));
                }
            }
            else if (trimmed.StartsWith("vt ", StringComparison.Ordinal))
            {
                var parts = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 3)
                {
                    double u = double.Parse(parts[1], CultureInfo.InvariantCulture);
                    double v = 1.0 - double.Parse(parts[2], CultureInfo.InvariantCulture);
                    rawUvs.Add(new Point(u, v));
                }
            }
            else if (trimmed.StartsWith("f ", StringComparison.Ordinal))
            {
                var parts = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 4)
                {
                    for (int i = 1; i <= 3; i++)
                    {
                        var comp = parts[i].Split('/');
                        int vIdx = int.Parse(comp[0], CultureInfo.InvariantCulture) - 1;
                        int vtIdx = comp.Length > 1 && int.TryParse(comp[1], out int parsedVt) ? parsedVt - 1 : vIdx;

                        indices.Add(positions.Count);
                        positions.Add(rawVertices[vIdx]);
                        uvs.Add(vtIdx >= 0 && vtIdx < rawUvs.Count ? rawUvs[vtIdx] : new Point(0, 0));
                    }
                }
            }
        }

        return new MeshGeometry3D
        {
            Positions = positions,
            TextureCoordinates = uvs,
            TriangleIndices = indices
        };
    }

    private static AnimData? LoadAnim(Stream stream)
    {
        using var doc = JsonDocument.Parse(stream);
        var root = doc.RootElement;
        double frameLength = root.TryGetProperty("frameLength", out var fl) ? fl.GetDouble() : 0;
        double animSpeed = root.TryGetProperty("animSpeed", out var spd) ? spd.GetDouble() : 1.0;

        var frames = new List<AnimFrame>();
        if (root.TryGetProperty("frames", out var framesEl))
        {
            foreach (var f in framesEl.EnumerateArray())
            {
                var keys = new List<AnimKey>();
                if (f.TryGetProperty("keys", out var keysEl))
                {
                    foreach (var k in keysEl.EnumerateArray())
                    {
                        keys.Add(new AnimKey(
                            k.GetProperty("time").GetDouble(),
                            k.GetProperty("value").GetDouble()));
                    }
                }

                var vdEl = f.GetProperty("vertexData");
                var vd = new double[vdEl.GetArrayLength()];
                int idx = 0;
                foreach (var val in vdEl.EnumerateArray())
                {
                    vd[idx++] = val.GetDouble();
                }

                frames.Add(new AnimFrame(keys, vd));
            }
        }

        return new AnimData(frameLength, animSpeed, frames);
    }

    private sealed record AnimData(double FrameLength, double AnimSpeed, IReadOnlyList<AnimFrame> Frames);
    private sealed record AnimFrame(IReadOnlyList<AnimKey> Keys, double[] VertexData);
    private sealed record AnimKey(double Time, double Value);
}
