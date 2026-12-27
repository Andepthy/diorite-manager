using DioriteManager.Infrastructure.Security;

namespace DioriteManager.Infrastructure.Tests;

public sealed class WindowsLlmCredentialStoreTests
{
    [Fact]
    public async Task SaveReadOverwriteAndDelete_RoundTripInWindowsCredentialManager()
    {
        var store = new WindowsLlmCredentialStore();
        var profileId = Guid.NewGuid();
        try
        {
            Assert.Null(await store.GetApiKeyAsync(profileId));

            await store.SaveApiKeyAsync(profileId, "first-test-key");
            Assert.Equal("first-test-key", await store.GetApiKeyAsync(profileId));

            await store.SaveApiKeyAsync(profileId, "second-test-key");
            Assert.Equal("second-test-key", await store.GetApiKeyAsync(profileId));

            await store.DeleteApiKeyAsync(profileId);
            Assert.Null(await store.GetApiKeyAsync(profileId));

            // Deletion is idempotent.
            await store.DeleteApiKeyAsync(profileId);
        }
        finally
        {
            await store.DeleteApiKeyAsync(profileId);
        }
    }
}
