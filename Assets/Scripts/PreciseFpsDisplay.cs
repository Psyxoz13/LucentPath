using System.Collections.Generic;
using System.Text;
using Unity.Profiling;
using Unity.Profiling.LowLevel.Unsafe;
using UnityEngine;

[DisallowMultipleComponent]
public class PreciseFpsDisplay : MonoBehaviour
{
    public double InstantFps => _lastFrameDuration > 0d ? 1.0 / _lastFrameDuration : 0d;
    public double AverageFps => _averageDurationSum > 0d ? _averageDurationCount / _averageDurationSum : 0d;
    public double AverageFrameMs => _averageDurationCount > 0 ? _averageDurationSum / _averageDurationCount * 1000.0 : 0d;

    [SerializeField] private int _averageSampleCount = 3;
    [SerializeField] private Vector2 _position = new(10f, 10f);
    [SerializeField, Min(12)] private int _fontSize = 24;
    [SerializeField, Min(MinimumGraphWidth)] private int _graphWidth = 420;
    [SerializeField, Min(MinimumGraphHeight)] private int _graphHeight = 140;
    [SerializeField, Min(MinimumHistoryLength)] private int _graphHistoryLength = 300;
    [SerializeField, Min(4f)] private float _panelPadding = 10f;
    [SerializeField, Min(1f)] private float _graphMaxMs = 100f;
    [SerializeField, Min(0f)] private float _graphCenterMs = 50f;

    private readonly FrameTiming[] _frameTimings = new FrameTiming[1];
    private double _averageDurationSum;
    private int _averageDurationCount;
    private int _averageDurationWriteIndex;
    private double _lastTimestamp;
    private double _lastFrameDuration;
    private double _lastGpuFrameDurationMs;
    private bool _isGpuFrameDurationAvailable;
    private string _displayText = string.Empty;
    private int _displayLineCount = 2;

    private double[] _averageDurations;
    private float[] _graphSamples;
    private int _graphSampleCount;
    private int _graphSampleWriteIndex;
    private Texture2D _graphTexture;
    private Color32[] _graphPixels;
    private ProfilerRecorder _gfxUsedMemoryRecorder;
    private ProfilerRecorder _gfxReservedMemoryRecorder;

    private GUIStyle _textStyle;
    private GUIStyle _graphScaleStyle;
    private Rect _panelRect;
    private Rect _textRect;
    private Rect _graphRect;

    private const int GpuProfilerHistoryCapacity = 1;
    private const int MinimumGraphWidth = 360;
    private const int MinimumGraphHeight = 120;
    private const int MinimumHistoryLength = 120;
    private static readonly Color32 _panelColor = new(0, 0, 0, 170);
    private static readonly Color32 _graphBackgroundColor = new(6, 6, 6, 136);
    private static readonly Color32 _graphCenterLineColor = new(255, 255, 255, 96);
    private static readonly Color32 _graphFillColor = new(64, 220, 132, 68);
    private static readonly Color32 _graphLineColor = new(96, 255, 160, 255);
    private static readonly Color32 _graphPointColor = new(255, 255, 255, 255);

    private void Awake()
    {
        _averageDurations = new double[_averageSampleCount];

        EnsureGraphResources();
        RebuildDisplayText();
        UpdateLayout();
    }

    private void OnEnable()
    {
        ResetSamples();
        StartGpuRecorders();
        EnsureGraphResources();
        ClearGraphTexture();
        RebuildDisplayText();
        UpdateLayout();
    }

    private void OnDisable()
    {
        DisposeGpuRecorders();
    }

    private void OnValidate()
    {
        _graphWidth = Mathf.Max(MinimumGraphWidth, _graphWidth);
        _graphHeight = Mathf.Max(MinimumGraphHeight, _graphHeight);
        _graphHistoryLength = Mathf.Max(MinimumHistoryLength, _graphHistoryLength);
        _graphMaxMs = Mathf.Max(1f, _graphMaxMs);
        _graphCenterMs = Mathf.Clamp(_graphCenterMs, 0f, _graphMaxMs);

        EnsureGraphCounterOrder();
        EnsureGraphResources();
        RebuildDisplayText();
        UpdateLayout();
    }

    private void Update()
    {
        var now = Time.realtimeSinceStartupAsDouble;
        var dt = now - _lastTimestamp;

        _lastTimestamp = now;

        if (dt <= 0d)
        {
            return;
        }

        _lastFrameDuration = dt;

        AddAverageDuration(dt);
        AddGraphSample((float)(dt * 1000.0));
        UpdateGpuFrameTiming();
        RebuildDisplayText();
        UpdateLayout();
        RenderGraphTexture();
    }

    private void OnGUI()
    {
        EnsureStyles();

        var previousColor = GUI.color;

        GUI.color = _panelColor;

        GUI.DrawTexture(_panelRect, Texture2D.whiteTexture, ScaleMode.StretchToFill, true);

        GUI.color = previousColor;

        GUI.Label(_textRect, _displayText, _textStyle);

        if (_graphTexture != null)
        {
            GUI.DrawTexture(_graphRect, _graphTexture, ScaleMode.StretchToFill, true);
            DrawGraphScaleLabels();
        }
    }

    private void OnDestroy()
    {
        DisposeGpuRecorders();
        ReleaseGraphTexture();
    }

    private void ResetSamples()
    {
        _averageDurationSum = 0d;
        _averageDurationCount = 0;
        _averageDurationWriteIndex = 0;
        _lastFrameDuration = 0d;
        _lastGpuFrameDurationMs = 0d;
        _isGpuFrameDurationAvailable = false;
        _lastTimestamp = Time.realtimeSinceStartupAsDouble;

        if (_graphSamples != null)
        {
            System.Array.Clear(_graphSamples, 0, _graphSamples.Length);
        }

        _graphSampleCount = 0;
        _graphSampleWriteIndex = 0;
    }

    private void EnsureStyles()
    {
        if (_textStyle == null)
        {
            _textStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = _fontSize,
                richText = false,
                alignment = TextAnchor.UpperLeft
            };

            _textStyle.normal.textColor = Color.white;
        }
        else if (_textStyle.fontSize != _fontSize)
        {
            _textStyle.fontSize = _fontSize;
        }

        if (_graphScaleStyle == null)
        {
            _graphScaleStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = Mathf.Max(11, _fontSize / 2),
                richText = false,
                alignment = TextAnchor.MiddleLeft
            };

            _graphScaleStyle.normal.textColor = Color.white;
            _graphScaleStyle.padding = new RectOffset(6, 0, 0, 0);
        }
        else
        {
            _graphScaleStyle.fontSize = Mathf.Max(11, _fontSize / 2);
        }
    }

    private void EnsureGraphResources()
    {
        if (_graphSamples == null || _graphSamples.Length != _graphHistoryLength)
        {
            _graphSamples = new float[_graphHistoryLength];
            _graphSampleCount = Mathf.Min(_graphSampleCount, _graphSamples.Length);
            _graphSampleWriteIndex = Mathf.Clamp(_graphSampleWriteIndex, 0, Mathf.Max(0, _graphSamples.Length - 1));
        }

        var needsTexture = _graphTexture == null || _graphTexture.width != _graphWidth || _graphTexture.height != _graphHeight;

        if (needsTexture == false)
        {
            return;
        }

        ReleaseGraphTexture();

        _graphTexture = new Texture2D(_graphWidth, _graphHeight, TextureFormat.RGBA32, false, true)
        {
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Point,
            hideFlags = HideFlags.HideAndDontSave
        };

        _graphPixels = new Color32[_graphWidth * _graphHeight];

        ClearGraphTexture();
    }

    private void ReleaseGraphTexture()
    {
        if (_graphTexture == null)
        {
            return;
        }

        if (Application.isPlaying)
        {
            Destroy(_graphTexture);
        }
        else
        {
            DestroyImmediate(_graphTexture);
        }

        _graphTexture = null;
        _graphPixels = null;
    }

    private void UpdateLayout()
    {
        var lineHeight = _fontSize + Mathf.Max(4f, _fontSize * .15f);
        var textHeight = Mathf.Max(_fontSize * 2.5f, _displayLineCount * lineHeight + 4f);
        var panelWidth = Mathf.Max(_graphWidth + _panelPadding * 2f, 620f);

        _panelRect = new Rect(_position.x, _position.y, panelWidth, 0f);
        _textRect = new Rect(_position.x + _panelPadding, _position.y + _panelPadding, panelWidth - _panelPadding * 2f, textHeight);
        _graphRect = new Rect(_position.x + _panelPadding, _textRect.yMax + _panelPadding * .5f, _graphWidth, _graphHeight);
        _panelRect.height = _graphRect.yMax - _panelRect.y + _panelPadding;
    }

    private void AddAverageDuration(double dt)
    {
        if (_averageDurationCount == _averageSampleCount)
        {
            _averageDurationSum -= _averageDurations[_averageDurationWriteIndex];
        }
        else
        {
            _averageDurationCount++;
        }

        _averageDurations[_averageDurationWriteIndex] = dt;

        _averageDurationSum += dt;

        _averageDurationWriteIndex = (_averageDurationWriteIndex + 1) % _averageSampleCount;
    }

    private void AddGraphSample(float frameMs)
    {
        _graphSamples[_graphSampleWriteIndex] = frameMs;
        _graphSampleWriteIndex = (_graphSampleWriteIndex + 1) % _graphSamples.Length;
        _graphSampleCount = Mathf.Min(_graphSampleCount + 1, _graphSamples.Length);
    }

    private float GetGraphSample(int orderedIndex)
    {
        var oldestIndex = (_graphSampleWriteIndex - _graphSampleCount + _graphSamples.Length) % _graphSamples.Length;
        var sampleIndex = (oldestIndex + orderedIndex) % _graphSamples.Length;

        return _graphSamples[sampleIndex];
    }

    private void RebuildDisplayText()
    {
        var builder = new StringBuilder(512);

        builder.Append($"FPS (avg{_averageSampleCount}): ").Append(AverageFps.ToString("0.0")).Append('\n');
        builder.Append($"Frame (avg{_averageSampleCount}): ").Append(AverageFrameMs.ToString("0.00")).Append(" ms").Append('\n');
        builder.Append("GPU Frame: ").Append(FormatGpuFrameTime()).Append('\n');
        builder.Append("VRAM: ").Append(FormatGpuMemoryLine());

        _displayText = builder.ToString();
        _displayLineCount = CountDisplayLines(_displayText);
    }

    private void EnsureGraphCounterOrder()
    {
        _graphCenterMs = Mathf.Clamp(_graphCenterMs, 0f, _graphMaxMs);
    }

    private void StartGpuRecorders()
    {
        _gfxUsedMemoryRecorder = TryStartRecorder(ProfilerCategory.Memory, "Gfx Used Memory");
        _gfxReservedMemoryRecorder = TryStartRecorder(ProfilerCategory.Memory, "Gfx Reserved Memory");
    }

    private void DisposeGpuRecorders()
    {
        DisposeRecorder(ref _gfxUsedMemoryRecorder);
        DisposeRecorder(ref _gfxReservedMemoryRecorder);
    }

    private static void DisposeRecorder(ref ProfilerRecorder recorder)
    {
        if (recorder.Valid == false)
        {
            return;
        }

        recorder.Dispose();

        recorder = default;
    }

    private static ProfilerRecorder TryStartRecorder(ProfilerCategory category, string counterName)
    {
        var handles = new List<ProfilerRecorderHandle>();

        ProfilerRecorderHandle.GetAvailable(handles);

        for (var i = 0; i < handles.Count; i++)
        {
            var description = ProfilerRecorderHandle.GetDescription(handles[i]);

            if (description.Category == category && description.Name == counterName)
            {
                return ProfilerRecorder.StartNew(category, counterName, GpuProfilerHistoryCapacity);
            }
        }

        return default;
    }

    private void UpdateGpuFrameTiming()
    {
        _isGpuFrameDurationAvailable = false;

        FrameTimingManager.CaptureFrameTimings();

        var capturedCount = FrameTimingManager.GetLatestTimings(1u, _frameTimings);

        if (capturedCount == 0)
        {
            return;
        }

        var gpuFrameTimeMs = _frameTimings[0].gpuFrameTime;

        if (gpuFrameTimeMs <= 0d)
        {
            return;
        }

        _lastGpuFrameDurationMs = gpuFrameTimeMs;
        _isGpuFrameDurationAvailable = true;
    }

    private string FormatGpuFrameTime()
    {
        return _isGpuFrameDurationAvailable ? $"{_lastGpuFrameDurationMs:0.00} ms" : "n/a";
    }

    private string FormatGpuMemoryLine()
    {
        var usedBytes = _gfxUsedMemoryRecorder.Valid ? _gfxUsedMemoryRecorder.LastValue : 0L;
        var reservedBytes = _gfxReservedMemoryRecorder.Valid ? _gfxReservedMemoryRecorder.LastValue : 0L;
        var totalMb = SystemInfo.graphicsMemorySize;

        var usedText = _gfxUsedMemoryRecorder.Valid ? FormatBytesToMegabytes(usedBytes) : "n/a";
        var reservedText = _gfxReservedMemoryRecorder.Valid ? FormatBytesToMegabytes(reservedBytes) : "n/a";
        var totalText = totalMb > 0 ? $"{totalMb} MB" : "n/a";

        return $"{usedText} used / {reservedText} reserved / {totalText} total";
    }

    private static string FormatBytesToMegabytes(long bytes)
    {
        return $"{bytes / (1024.0 * 1024.0):0.0} MB";
    }

    private static int CountDisplayLines(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 1;
        }

        var count = 1;

        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                count++;
            }
        }

        return count;
    }

    private void DrawGraphScaleLabels()
    {
        var labelHeight = Mathf.Max(18f, _graphScaleStyle.lineHeight);
        var minRect = new Rect(_graphRect.x + 4f, _graphRect.yMax - labelHeight - 2f, 120f, labelHeight);
        var maxRect = new Rect(_graphRect.x + 4f, _graphRect.y + 2f, 120f, labelHeight);
        var centerY = GetGraphYForFrameMs(_graphCenterMs);

        var centerLabelY = Mathf.Clamp(
            _graphRect.y + (_graphHeight - 1 - centerY) - labelHeight * .5f,
            _graphRect.y + 2f,
            _graphRect.yMax - labelHeight - 2f);

        var centerRect = new Rect(_graphRect.x + 4f, centerLabelY, 120f, labelHeight);

        GUI.Label(minRect, "0 ms", _graphScaleStyle);
        GUI.Label(maxRect, $"{_graphMaxMs:0.##} ms", _graphScaleStyle);
        GUI.Label(centerRect, $"{_graphCenterMs:0.##} ms", _graphScaleStyle);
    }

    private void ClearGraphTexture()
    {
        if (_graphTexture == null || _graphPixels == null)
        {
            return;
        }

        for (var i = 0; i < _graphPixels.Length; i++)
        {
            _graphPixels[i] = _graphBackgroundColor;
        }

        _graphTexture.SetPixels32(_graphPixels);
        _graphTexture.Apply(false, false);
    }

    private void RenderGraphTexture()
    {
        if (_graphTexture == null || _graphPixels == null)
        {
            return;
        }

        for (var i = 0; i < _graphPixels.Length; i++)
        {
            _graphPixels[i] = _graphBackgroundColor;
        }

        if (_graphSampleCount > 1)
        {
            var previousPoint = GetGraphPoint(0);

            FillColumn(previousPoint.x, previousPoint.y, _graphFillColor);

            for (var i = 1; i < _graphSampleCount; i++)
            {
                var currentPoint = GetGraphPoint(i);

                FillColumn(currentPoint.x, currentPoint.y, _graphFillColor);
                DrawLine(previousPoint.x, previousPoint.y, currentPoint.x, currentPoint.y, _graphLineColor);

                previousPoint = currentPoint;
            }

            DrawPoint(previousPoint.x, previousPoint.y, _graphPointColor);
        }
        else if (_graphSampleCount == 1)
        {
            var point = GetGraphPoint(0);

            DrawPoint(point.x, point.y, _graphPointColor);
        }

        DrawHorizontalLine(GetGraphYForFrameMs(_graphCenterMs), _graphCenterLineColor);

        _graphTexture.SetPixels32(_graphPixels);
        _graphTexture.Apply(false, false);
    }

    private Vector2Int GetGraphPoint(int orderedIndex)
    {
        var x = _graphSampleCount <= 1
            ? _graphWidth - 1
            : Mathf.RoundToInt((float)orderedIndex / (_graphSampleCount - 1) * (_graphWidth - 1));

        var y = GetGraphYForFrameMs(GetGraphSample(orderedIndex));

        return new Vector2Int(x, y);
    }

    private int GetGraphYForFrameMs(float frameMs)
    {
        var normalizedFrameMs = Mathf.Clamp01(frameMs / _graphMaxMs);

        return Mathf.RoundToInt(normalizedFrameMs * (_graphHeight - 1));
    }

    private void DrawHorizontalLine(int y, Color32 color)
    {
        if ((uint)y >= _graphHeight)
        {
            return;
        }

        for (var x = 0; x < _graphWidth; x++)
        {
            SetGraphPixel(x, y, color);
        }
    }

    private void FillColumn(int x, int y, Color32 color)
    {
        if ((uint)x >= _graphWidth)
        {
            return;
        }

        for (var fillY = 0; fillY <= y; fillY++)
        {
            SetGraphPixel(x, fillY, color);
        }
    }

    private void DrawPoint(int x, int y, Color32 color)
    {
        SetGraphPixel(x, y, color);
        SetGraphPixel(x - 1, y, color);
        SetGraphPixel(x + 1, y, color);
        SetGraphPixel(x, y - 1, color);
        SetGraphPixel(x, y + 1, color);
    }

    private void DrawLine(int x0, int y0, int x1, int y1, Color32 color)
    {
        var dx = Mathf.Abs(x1 - x0);
        var dy = Mathf.Abs(y1 - y0);
        var sx = x0 < x1 ? 1 : -1;
        var sy = y0 < y1 ? 1 : -1;
        var err = dx - dy;

        while (true)
        {
            SetGraphPixel(x0, y0, color);

            if (x0 == x1 && y0 == y1)
            {
                break;
            }

            var doubledError = err * 2;

            if (doubledError > -dy)
            {
                err -= dy;
                x0 += sx;
            }

            if (doubledError < dx)
            {
                err += dx;
                y0 += sy;
            }
        }
    }

    private void SetGraphPixel(int x, int y, Color32 color)
    {
        if ((uint)x >= _graphWidth || (uint)y >= _graphHeight)
        {
            return;
        }

        _graphPixels[y * _graphWidth + x] = color;
    }
}
