using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;
using static LucentPath.Rendering.PipelineShaderProperties;

namespace LucentPath.Rendering
{
    internal class DXRSceneGpuUploader
    {
        private readonly DXRPipelineResources _context;

        private static uint[] _sobolMatrices;
        private GpuLight[] _staging = Array.Empty<GpuLight>();
        private GpuLight[] _uploaded = Array.Empty<GpuLight>();
        private int _uploadedCount = -1;
        private readonly DistantLightIndexBuffer _distant = new();
        private float _analyticPower;

        public DXRSceneGpuUploader(DXRPipelineResources context)
        {
            _context = context;
        }

        public ReadOnlySpan<GpuLight> PrepareLights(CommandBuffer cmd, CullingResults cullingResults, out int analyticAreaLightCount)
        {
            int count = GpuLightBuilder.BuildFromCullingResults(cullingResults, _context.Asset.PathTracingSettings.MaxLights,
                ref _staging, out analyticAreaLightCount);
            ReadOnlySpan<GpuLight> lights = _staging.AsSpan(0, count);
            if (count != _uploadedCount || _context.LightBuffer == null ||
                !MemoryMarshal.AsBytes(lights).SequenceEqual(MemoryMarshal.AsBytes(_uploaded.AsSpan(0, count))))
            {
                int capacity = Mathf.Max(1, count);
                if (_context.LightBuffer == null || _context.LightBuffer.count < capacity)
                {
                    ReleaseBuffer(ref _context.LightBuffer);
                    _context.LightBuffer = new ComputeBuffer(Mathf.NextPowerOfTwo(capacity), Marshal.SizeOf<GpuLight>(), ComputeBufferType.Structured);
                }

                _context.LightBuffer.SetData(count == 0 ? _context.DummyLight : _staging, 0, 0, capacity);
                _distant.Build(lights);
                _analyticPower = Lighting.LightPowerEstimator.ComputeAnalyticTotalPower(lights);
                (_uploaded, _staging) = (_staging, _uploaded);
                _uploadedCount = count;
            }

            _distant.BindGlobals(cmd);
            Lighting.LightPowerEstimator.PushAnalyticTotalPower(cmd, _analyticPower);
            return lights;
        }

        public void EnsureSobolMatricesBuffer()
        {
            if (_context.SobolMatricesBuffer != null)
            {
                return;
            }

            var sobolMatrices = LoadSobolMatrices();

            _context.SobolMatricesBuffer = new ComputeBuffer(sobolMatrices.Length, sizeof(uint), ComputeBufferType.Structured);

            _context.SobolMatricesBuffer.SetData(sobolMatrices);
        }

        public void Dispose()
        {
            _distant.Dispose();
            ReleaseBuffer(ref _context.LightBuffer);
            ReleaseBuffer(ref _context.SobolMatricesBuffer);
        }

        private static void ReleaseBuffer(ref ComputeBuffer buffer)
        {
            if (buffer == null)
            {
                return;
            }

            buffer.Release();

            buffer = null;
        }

        private static uint[] LoadSobolMatrices()
        {
            var requiredCount = SobolDimensionCount * SobolMatrixSize;

            if (_sobolMatrices != null && _sobolMatrices.Length == requiredCount)
            {
                return _sobolMatrices;
            }

            _sobolMatrices = Sampling.LucentPathSampling.GetSobolMatrices(SobolDimensionCount, SobolMatrixSize);

            return _sobolMatrices;
        }
    }
}
