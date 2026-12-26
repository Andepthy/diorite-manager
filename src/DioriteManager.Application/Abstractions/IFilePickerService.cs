namespace DioriteManager.Application.Abstractions;

public interface IFilePickerService
{
    Task<string?> PickExecutableAsync();

    Task<string?> PickBackupFileForOpenAsync();

    Task<string?> PickBackupFileForSaveAsync(string suggestedFileName);
}
