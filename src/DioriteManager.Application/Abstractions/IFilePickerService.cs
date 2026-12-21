namespace DioriteManager.Application.Abstractions;

public interface IFilePickerService
{
    Task<string?> PickExecutableAsync();
}
