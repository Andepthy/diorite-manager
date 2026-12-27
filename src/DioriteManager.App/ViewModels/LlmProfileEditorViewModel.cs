using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DioriteManager.Application.Settings;

namespace DioriteManager.App.ViewModels;

public sealed partial class LlmProfileEditorViewModel : ObservableObject
{
    private readonly SettingsViewModel _settings;
    private readonly ILlmConnectionChecker _connectionChecker;
    private readonly Guid? _editingProfileId;
    private readonly string _existingApiKey;
    private bool _suppressFetchedModelSelection;

    public bool IsEditMode => _editingProfileId.HasValue;

    public string DialogTitle => IsEditMode ? "编辑 LLM 配置" : "添加 LLM 配置";

    public string PrimaryButtonText => IsEditMode ? "保存" : "添加";

    public bool HasExistingApiKey { get; }

    public string ApiKeyPlaceholder => HasExistingApiKey ? "已保存，留空则保持不变" : "输入 API Key";

    public ObservableCollection<string> FetchedModels { get; } = [];

    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ApiBase { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Model { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ApiKey { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? SelectedFetchedModel { get; set; }

    [ObservableProperty]
    public partial string NameError { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ApiBaseError { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ModelError { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ApiKeyError { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string GeneralError { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ConnectionSuccessMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ConnectionErrorMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsCheckingConnection { get; set; }

    [ObservableProperty]
    public partial bool IsSaving { get; set; }

    public bool HasNameError => !string.IsNullOrEmpty(NameError);
    public bool HasApiBaseError => !string.IsNullOrEmpty(ApiBaseError);
    public bool HasModelError => !string.IsNullOrEmpty(ModelError);
    public bool HasApiKeyError => !string.IsNullOrEmpty(ApiKeyError);
    public bool HasGeneralError => !string.IsNullOrEmpty(GeneralError);
    public bool HasConnectionSuccess => !string.IsNullOrEmpty(ConnectionSuccessMessage);
    public bool HasConnectionError => !string.IsNullOrEmpty(ConnectionErrorMessage);
    public bool HasFetchedModels => FetchedModels.Count > 0;
    public bool CanCheckConnection => !IsCheckingConnection;

    public LlmProfileListItemViewModel? SavedProfile { get; private set; }

    public LlmProfileEditorViewModel(
        SettingsViewModel settings,
        ILlmConnectionChecker connectionChecker,
        LlmTranslationProfile? existing,
        bool hasExistingApiKey)
    {
        _settings = settings;
        _connectionChecker = connectionChecker;
        _editingProfileId = existing?.Id;
        _existingApiKey = existing?.ApiKey ?? string.Empty;
        HasExistingApiKey = existing is not null && hasExistingApiKey;
        if (existing is not null)
        {
            Name = existing.Name;
            ApiBase = existing.ApiBase;
            Model = existing.Model;
        }
    }

    partial void OnNameChanged(string value) => NameError = string.Empty;

    partial void OnApiBaseChanged(string value)
    {
        ApiBaseError = string.Empty;
        ClearConnectionFeedback(clearModels: true);
    }

    partial void OnModelChanged(string value) => ModelError = string.Empty;

    partial void OnApiKeyChanged(string value)
    {
        ApiKeyError = string.Empty;
        ClearConnectionFeedback(clearModels: true);
    }

    partial void OnSelectedFetchedModelChanged(string? value)
    {
        if (!_suppressFetchedModelSelection && !string.IsNullOrWhiteSpace(value))
        {
            Model = value;
        }
    }

    partial void OnNameErrorChanged(string value) => OnPropertyChanged(nameof(HasNameError));
    partial void OnApiBaseErrorChanged(string value) => OnPropertyChanged(nameof(HasApiBaseError));
    partial void OnModelErrorChanged(string value) => OnPropertyChanged(nameof(HasModelError));
    partial void OnApiKeyErrorChanged(string value) => OnPropertyChanged(nameof(HasApiKeyError));
    partial void OnGeneralErrorChanged(string value) => OnPropertyChanged(nameof(HasGeneralError));
    partial void OnConnectionSuccessMessageChanged(string value) =>
        OnPropertyChanged(nameof(HasConnectionSuccess));
    partial void OnConnectionErrorMessageChanged(string value) =>
        OnPropertyChanged(nameof(HasConnectionError));
    partial void OnIsCheckingConnectionChanged(bool value)
    {
        OnPropertyChanged(nameof(CanCheckConnection));
        CheckConnectionCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanCheckConnection))]
    private async Task CheckConnectionAsync()
    {
        ClearConnectionFeedback(clearModels: true);
        ApiBaseError = string.Empty;
        ApiKeyError = string.Empty;
        var apiBase = ApiBase.Trim();
        if (LlmProfileValidation.ValidateApiBase(apiBase) is { } apiBaseError)
        {
            ApiBaseError = apiBaseError;
            return;
        }

        var apiKey = string.IsNullOrWhiteSpace(ApiKey) ? _existingApiKey.Trim() : ApiKey.Trim();
        if (LlmProfileValidation.ValidateApiKey(apiKey, required: true) is { } apiKeyError)
        {
            ApiKeyError = apiKeyError;
            return;
        }

        IsCheckingConnection = true;
        try
        {
            var result = await _connectionChecker.CheckAsync(apiBase, apiKey);
            if (!result.IsSuccess)
            {
                ConnectionErrorMessage = result.ErrorMessage ?? "检查 LLM 连接失败。";
                return;
            }

            FetchedModels.Clear();
            foreach (var model in result.Models)
            {
                FetchedModels.Add(model);
            }

            OnPropertyChanged(nameof(HasFetchedModels));
            _suppressFetchedModelSelection = true;
            try
            {
                SelectedFetchedModel = FetchedModels.FirstOrDefault(model =>
                    string.Equals(model, Model.Trim(), StringComparison.OrdinalIgnoreCase));
            }
            finally
            {
                _suppressFetchedModelSelection = false;
            }

            ConnectionSuccessMessage = FetchedModels.Count == 0
                ? "连接成功，但服务未返回模型列表，可手动填写模型。"
                : $"连接成功，获取到 {FetchedModels.Count} 个模型。";
        }
        catch (OperationCanceledException) when (IsCheckingConnection)
        {
            ConnectionErrorMessage = "检查 LLM 连接已取消。";
        }
        catch (Exception exception)
        {
            ConnectionErrorMessage = $"检查 LLM 连接失败：{exception.Message}";
        }
        finally
        {
            IsCheckingConnection = false;
        }
    }

    public async Task<bool> SaveAsync(CancellationToken cancellationToken = default)
    {
        ClearErrors();
        IsSaving = true;
        try
        {
            var apiKey = string.IsNullOrWhiteSpace(ApiKey) ? _existingApiKey.Trim() : ApiKey.Trim();
            var profile = LlmProfileValidation.Normalize(new LlmTranslationProfile
            {
                Id = _editingProfileId ?? Guid.NewGuid(),
                Name = Name,
                ApiBase = ApiBase,
                Model = Model,
                ApiKey = apiKey
            });
            var errors = LlmProfileValidation.Validate(profile).ToDictionary();
            if (string.IsNullOrWhiteSpace(profile.ApiKey))
            {
                errors[LlmProfileValidation.ApiKeyField] = "请填写 API Key。";
            }
            else if (LlmProfileValidation.ValidateApiKey(profile.ApiKey, required: true) is { } apiKeyError)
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
                    string.IsNullOrWhiteSpace(ApiKey) ? null : profile.ApiKey),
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
    }

    private void ClearErrors()
    {
        NameError = string.Empty;
        ApiBaseError = string.Empty;
        ModelError = string.Empty;
        ApiKeyError = string.Empty;
        GeneralError = string.Empty;
    }

    private void ClearConnectionFeedback(bool clearModels)
    {
        ConnectionSuccessMessage = string.Empty;
        ConnectionErrorMessage = string.Empty;
        if (!clearModels)
        {
            return;
        }

        FetchedModels.Clear();
        OnPropertyChanged(nameof(HasFetchedModels));
        _suppressFetchedModelSelection = true;
        try
        {
            SelectedFetchedModel = null;
        }
        finally
        {
            _suppressFetchedModelSelection = false;
        }
    }
}
