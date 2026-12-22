using DioriteManager.Core.Abstractions;
using DioriteManager.Core.Templates;

namespace DioriteManager.Application.Templates;

public sealed record TemplateDto(
    Guid Id,
    TemplateKind Kind,
    string Name,
    string Content,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc)
{
    public static TemplateDto FromEntity(Template template) => new(
        template.Id,
        template.Kind,
        template.Name,
        template.Content,
        template.CreatedAtUtc,
        template.UpdatedAtUtc);
}

public sealed record TemplateInput(TemplateKind Kind, string Name, string Content);

public sealed record TemplateUpdateInput(string Name, string Content);

public sealed record TemplateOperationResult<T>(
    bool IsSuccess,
    T? Value,
    string? ErrorMessage,
    IReadOnlyDictionary<string, string> FieldErrors)
{
    public static TemplateOperationResult<T> Success(T value) =>
        new(true, value, null, new Dictionary<string, string>());

    public static TemplateOperationResult<T> Failure(
        IReadOnlyDictionary<string, string> fieldErrors) =>
        new(false, default, fieldErrors.Values.FirstOrDefault() ?? "模板输入验证未通过。", fieldErrors);

    public static TemplateOperationResult<T> Failure(string errorMessage) =>
        new(false, default, errorMessage, new Dictionary<string, string>());
}

public interface ITemplateService
{
    Task<IReadOnlyList<TemplateDto>> GetTemplatesAsync(
        TemplateKind? kind = null,
        CancellationToken cancellationToken = default);

    Task<TemplateDto?> GetTemplateAsync(Guid id, CancellationToken cancellationToken = default);

    Task<TemplateOperationResult<TemplateDto>> CreateTemplateAsync(
        TemplateInput input,
        CancellationToken cancellationToken = default);

    Task<TemplateOperationResult<TemplateDto>> UpdateTemplateAsync(
        Guid id,
        TemplateUpdateInput input,
        CancellationToken cancellationToken = default);

    Task<TemplateOperationResult<bool>> DeleteTemplateAsync(
        Guid id,
        CancellationToken cancellationToken = default);
}

public sealed class TemplateService(ITemplateRepository repository, TimeProvider timeProvider) : ITemplateService
{
    public const string NameField = "Name";
    public const string ContentField = "Content";

    public async Task<IReadOnlyList<TemplateDto>> GetTemplatesAsync(
        TemplateKind? kind = null,
        CancellationToken cancellationToken = default) =>
        (await repository.GetAllAsync(kind, cancellationToken).ConfigureAwait(false))
            .Select(TemplateDto.FromEntity)
            .ToList();

    public async Task<TemplateDto?> GetTemplateAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var template = await repository.GetByIdAsync(id, cancellationToken).ConfigureAwait(false);
        return template is null ? null : TemplateDto.FromEntity(template);
    }

    public async Task<TemplateOperationResult<TemplateDto>> CreateTemplateAsync(
        TemplateInput input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var name = input.Name.Trim();
        var errors = await ValidateAsync(input.Kind, name, input.Content, excludeId: null, cancellationToken)
            .ConfigureAwait(false);
        if (errors.Count > 0)
        {
            return TemplateOperationResult<TemplateDto>.Failure(errors);
        }

        var now = timeProvider.GetUtcNow();
        var template = new Template
        {
            Id = Guid.NewGuid(),
            Kind = input.Kind,
            Name = name,
            Content = input.Content,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
        await repository.AddAsync(template, cancellationToken).ConfigureAwait(false);
        return TemplateOperationResult<TemplateDto>.Success(TemplateDto.FromEntity(template));
    }

    public async Task<TemplateOperationResult<TemplateDto>> UpdateTemplateAsync(
        Guid id,
        TemplateUpdateInput input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var existing = await repository.GetByIdAsync(id, cancellationToken).ConfigureAwait(false);
        if (existing is null)
        {
            return TemplateOperationResult<TemplateDto>.Failure("未找到要编辑的模板。");
        }

        var name = input.Name.Trim();
        var errors = await ValidateAsync(existing.Kind, name, input.Content, id, cancellationToken)
            .ConfigureAwait(false);
        if (errors.Count > 0)
        {
            return TemplateOperationResult<TemplateDto>.Failure(errors);
        }

        existing.Name = name;
        existing.Content = input.Content;
        existing.UpdatedAtUtc = timeProvider.GetUtcNow();
        if (!await repository.UpdateAsync(existing, cancellationToken).ConfigureAwait(false))
        {
            return TemplateOperationResult<TemplateDto>.Failure("未找到要编辑的模板。");
        }

        return TemplateOperationResult<TemplateDto>.Success(TemplateDto.FromEntity(existing));
    }

    public async Task<TemplateOperationResult<bool>> DeleteTemplateAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        var deleted = await repository.DeleteAsync(id, cancellationToken).ConfigureAwait(false);
        return deleted
            ? TemplateOperationResult<bool>.Success(true)
            : TemplateOperationResult<bool>.Failure("未找到要删除的模板。");
    }

    private async Task<Dictionary<string, string>> ValidateAsync(
        TemplateKind kind,
        string name,
        string content,
        Guid? excludeId,
        CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string>();
        if (TemplateValidation.ValidateName(name) is { } nameError)
        {
            errors[NameField] = nameError;
        }
        else if (await repository.ExistsByNameAsync(kind, name, excludeId, cancellationToken).ConfigureAwait(false))
        {
            errors[NameField] = "同一用途下已存在同名模板。";
        }

        if (TemplateValidation.ValidateContent(content) is { } contentError)
        {
            errors[ContentField] = contentError;
        }

        return errors;
    }
}
