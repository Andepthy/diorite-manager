using DioriteManager.Core.Templates;

namespace DioriteManager.Core.Abstractions;

public interface ITemplateRepository
{
    Task<IReadOnlyList<Template>> GetAllAsync(
        TemplateKind? kind = null,
        CancellationToken cancellationToken = default);

    Task<Template?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    Task<bool> ExistsByNameAsync(
        TemplateKind kind,
        string normalizedName,
        Guid? excludeId = null,
        CancellationToken cancellationToken = default);

    Task AddAsync(Template template, CancellationToken cancellationToken = default);

    Task<bool> UpdateAsync(Template template, CancellationToken cancellationToken = default);

    Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default);
}
