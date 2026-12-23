using DioriteManager.Core.Jobs;

namespace DioriteManager.Core.Tests;

public sealed class JobStepTests
{
    [Fact]
    public void Complete_AllowsSuccessWithWarningToKeepToleratedNonzeroExitCode()
    {
        var step = new JobStep { Status = JobStepStatus.Running };
        var finishedAt = new DateTimeOffset(2026, 12, 23, 6, 0, 0, TimeSpan.Zero);

        step.Complete(
            JobStepStatus.SucceededWithWarning,
            finishedAt,
            unchecked((int)0xC0000409),
            "known crash on exit");

        Assert.Equal(JobStepStatus.SucceededWithWarning, step.Status);
        Assert.Equal(unchecked((int)0xC0000409), step.ExitCode);
        Assert.Equal("known crash on exit", step.ErrorSummary);
    }

    [Fact]
    public void Complete_StillRejectsNonzeroExitCodeForPlainSuccess()
    {
        var step = new JobStep { Status = JobStepStatus.Running };

        Assert.Throws<InvalidOperationException>(() =>
            step.Complete(
                JobStepStatus.Succeeded,
                DateTimeOffset.UtcNow,
                1,
                "must not be marked as plain success"));
    }
}
