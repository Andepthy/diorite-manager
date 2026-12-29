namespace DioriteManager.Application.Abstractions;

public interface IFilePickerService
{
    Task<string?> PickExecutableAsync();

    Task<string?> PickBackupFileForOpenAsync();

    Task<string?> PickBackupFileForSaveAsync(string suggestedFileName);

    Task<string?> PickTextFileForOpenAsync();

    Task<string?> PickTextFileForSaveAsync(string suggestedFileName, string extension);
}
