using System.Collections;
using Unity.Jobs;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

[DisallowMultipleComponent]
public sealed class ShaderWarmupScreen : MonoBehaviour
{
    [SerializeField] private GraphicsStateCollection _collection;
    [SerializeField] private RectTransform _fill;
    [SerializeField] private Text _label;

    private JobHandle _warmupJob;

    private IEnumerator Start()
    {
        int nextScene = !Application.isEditor && gameObject.scene.buildIndex == 0 && SceneManager.sceneCountInBuildSettings > 1 ? 1 : -1;

        if (_collection == null || _collection.totalGraphicsStateCount == 0)
        {
            ShowUnavailable("No shader warmup data", nextScene);
            yield break;
        }

        if (!SystemInfo.supportsParallelPSOCreation || _collection.graphicsDeviceType != SystemInfo.graphicsDeviceType
            || (!Application.isEditor && _collection.runtimePlatform != Application.platform)
            || (!string.IsNullOrEmpty(_collection.qualityLevelName)
                && _collection.qualityLevelName != QualitySettings.names[QualitySettings.GetQualityLevel()]))
        {
            ShowUnavailable("Shader warmup data does not match this graphics configuration", nextScene);
            yield break;
        }

        int total = _collection.totalGraphicsStateCount;
        ShowProgress(_collection.completedWarmupCount, total);
        yield return null;

        const int statesPerBatch = 8;
        while (!_collection.isWarmedUp)
        {
            int previous = _collection.completedWarmupCount;
            _warmupJob = _collection.WarmUpProgressively(statesPerBatch);
            do
            {
                yield return null;
            } while (!_warmupJob.IsCompleted);

            _warmupJob.Complete();
            _warmupJob = default;

            int completed = _collection.completedWarmupCount;
            if (completed <= previous && !_collection.isWarmedUp)
            {
                ShowUnavailable("Shader warmup did not complete", nextScene);
                yield break;
            }

            ShowProgress(completed, total);
        }

        ShowProgress(total, total);
        Debug.Log($"Shader warmup completed for {total} graphics states.", this);
        if (nextScene >= 0)
        {
            yield return null;
            SceneManager.LoadSceneAsync(nextScene, LoadSceneMode.Single);
        }
    }

    private void OnDestroy()
    {
        _warmupJob.Complete();
    }

    private void ShowProgress(int completed, int total)
    {
        _fill.anchorMax = new Vector2(Mathf.Clamp01((float)completed / total), 1f);
        _label.text = $"Shaders  {(long)completed * 100 / total}%";
    }

    private void ShowUnavailable(string message, int nextScene)
    {
        _label.text = message;
        Debug.LogWarning(message, this);
        if (nextScene >= 0)
            SceneManager.LoadSceneAsync(nextScene, LoadSceneMode.Single);
    }
}
