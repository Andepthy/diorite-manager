using CommunityToolkit.Mvvm.ComponentModel;
using DioriteManager.Application.Settings;

namespace DioriteManager.App.ViewModels;

public sealed partial class LlmProfileEditorViewModel : ObservableObject
{
    private readonly SettingsViewModel _settings;
    private readonly Guid? _editingProfileId;

    public bool IsEditMode => _editingProfileId.HasValue;

    public string DialogTitle => IsEditMode ? "编辑 LLM 配置" : "添加 LLM 配置";

    public string PrimaryButtonText => IsEditMode ? "保存" : "添加";

    public bool HasExistingApiKey { get; }

    public string ApiKeyPlaceholder => HasExistingApiKey ? "已保存，留空则保持不变" : "输入 API Key";

    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ApiBase { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Model { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ApiKey { get; set; } = string.Empty;

    [ObservableProperty]
    public partial double BatchSize { get; set; } = LlmProfileValidation.DefaultBatchSize;

    [ObservableProperty]
    public partial double ThreadCount { get; set; } = LlmProfileValidation.DefaultThreadCount;

    [ObservableProperty]
    public partial string NameError { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ApiBaseError { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ModelError { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ApiKeyError { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string BatchSizeError { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ThreadCountError { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string GeneralError { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsSaving { get; set; }

    public bool HasNameError => !string.IsNullOrEmpty(NameError);
    public bool HasApiBaseError => !string.IsNullOrEmpty(ApiBaseError);
    public bool HasModelError => !string.IsNullOrEmpty(ModelError);
    public bool HasApiKeyError => !string.IsNullOrEmpty(ApiKeyError);
    public bool HasBatchSizeError => !string.IsNullOrEmpty(BatchSizeError);
    public bool HasThreadCountError => !string.IsNullOrEmpty(ThreadCountError);
    public bool HasGeneralError => !string.IsNullOrEmpty(GeneralError);
    public string BatchSizeText => Math.Round(BatchSize).ToString("0");
    public string ThreadCountText => Math.Round(ThreadCount).ToString("0");

    public LlmProfileListItemViewModel? SavedProfile { get; private set; }

    public LlmProfileEditorViewModel(
        SettingsViewModel settings,
        LlmTranslationProfile? existing,
        bool hasExistingApiKey)
    {
        _settings = settings;
        _editingProfileId = existing?.Id;
        HasExistingApiKey = existing is not null && hasExistingApiKey;
        if (existing is not null)
        {
            Name = existing.Name;
            ApiBase = existing.ApiBase;
            Model = existing.Model;
            BatchSize = existing.BatchSize;
            ThreadCount = existing.ThreadCount;
        }
    }

    partial void OnNameChanged(string value) => NameError = string.Empty;
    partial void OnApiBaseChanged(string value) => ApiBaseError = string.Empty;
    partial void OnModelChanged(string value) => ModelError = string.Empty;
    partial void OnApiKeyChanged(string value) => ApiKeyError = string.Empty;
    partial void OnBatchSizeChanged(double value)
    {
        BatchSizeError = string.Empty;
        OnPropertyChanged(nameof(BatchSizeText));
    }

    partial void OnThreadCountChanged(double value)
    {
        ThreadCountError = string.Empty;
        OnPropertyChanged(nameof(ThreadCountText));
    }

    partial void OnNameErrorChanged(string value) => OnPropertyChanged(nameof(HasNameError));
    partial void OnApiBaseErrorChanged(string value) => OnPropertyChanged(nameof(HasApiBaseError));
    partial void OnModelErrorChanged(string value) => OnPropertyChanged(nameof(HasModelError));
    partial void OnApiKeyErrorChanged(string value) => OnPropertyChanged(nameof(HasApiKeyError));
    partial void OnBatchSizeErrorChanged(string value) => OnPropertyChanged(nameof(HasBatchSizeError));
    partial void OnThreadCountErrorChanged(string value) => OnPropertyChanged(nameof(HasThreadCountError));
    partial void OnGeneralErrorChanged(string value) => OnPropertyChanged(nameof(HasGeneralError));

    public async Task<bool> SaveAsync(CancellationToken cancellationToken = default)
    {
        ClearErrors();
        IsSaving = true;
        try
        {
            var batchSize = (int)Math.Round(BatchSize);
            var threadCount = (int)Math.Round(ThreadCount);
            var profile = LlmProfileValidation.Normalize(new LlmTranslationProfile
            {
                Id = _editingProfileId ?? Guid.NewGuid(),
                Name = Name,
                ApiBase = ApiBase,
                Model = Model,
                BatchSize = batchSize,
                ThreadCount = threadCount
            });
            var errors = LlmProfileValidation.Validate(profile).ToDictionary();
            if (Math.Abs(BatchSize - batchSize) > 0.000001)
            {
                errors[LlmProfileValidation.BatchSizeField] = "批处理大小必须是整数。";
            }

            if (Math.Abs(ThreadCount - threadCount) > 0.000001)
            {
                errors[LlmProfileValidation.ThreadCountField] = "线程数必须是整数。";
            }

            var apiKey = string.IsNullOrWhiteSpace(ApiKey) ? null : ApiKey.Trim();
            if (apiKey is null && !HasExistingApiKey)
            {
                errors[LlmProfileValidation.ApiKeyField] = "请填写 API Key。";
            }
            else if (apiKey is not null &&
                     LlmProfileValidation.ValidateApiKey(apiKey, required: true) is { } apiKeyError)
            {
                errors[LlmProfileValidation.ApiKeyField] = apiKeyError;
            }

            if (errors.Count > 0)
            {
                ApplyFieldErrors(errors);
                return false;
            }

            var result = await _settings.SaveLlmProfileAsync(
                new LlmProfileEditRequest(
                    _editingProfileId,
                    profile.Name,
                    profile.ApiBase,
                    profile.Model,
                    apiKey,
                    profile.BatchSize,
                    profile.ThreadCount),
                cancellationToken);
            if (!result.IsSuccess)
            {
                ApplyFieldErrors(result.FieldErrors);
                GeneralError = result.GeneralError ?? "保存 LLM 配置失败。";
                return false;
            }

            SavedProfile = result.Profile;
            ApiKey = string.Empty;
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            GeneralError = $"保存 LLM 配置失败：{exception.Message}";
            return false;
        }
        finally
        {
            IsSaving = false;
        }
    }

    private void ApplyFieldErrors(IReadOnlyDictionary<string, string> errors)
    {
        NameError = errors.GetValueOrDefault(LlmProfileValidation.NameField, string.Empty);
        ApiBaseError = errors.GetValueOrDefault(LlmProfileValidation.ApiBaseField, string.Empty);
        ModelError = errors.GetValueOrDefault(LlmProfileValidation.ModelField, string.Empty);
        ApiKeyError = errors.GetValueOrDefault(LlmProfileValidation.ApiKeyField, string.Empty);
        BatchSizeError = errors.GetValueOrDefault(LlmProfileValidation.BatchSizeField, string.Empty);
        ThreadCountError = errors.GetValueOrDefault(LlmProfileValidation.ThreadCountField, string.Empty);
    }

    private void ClearErrors()
    {
        NameError = string.Empty;
        ApiBaseError = string.Empty;
        ModelError = string.Empty;
        ApiKeyError = string.Empty;
        BatchSizeError = string.Empty;
        ThreadCountError = string.Empty;
        GeneralError = string.Empty;
    }
}
