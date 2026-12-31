// Candidate C: replaces all three SDK tasks through $(VSTestTaskAssemblyFile). To be usable it must mirror every
// parameter of the SDK's private task contract; this list is what SDK 10.0.405 / 11.0.100 pass today.
using Microsoft.Build.Framework;

namespace Microsoft.TestPlatform.Build.Tasks;

public class VSTestTask : Microsoft.Build.Utilities.Task
{
    public ITaskItem? TestFileFullPath { get; set; }
    public string? VSTestSetting { get; set; }
    public ITaskItem[]? VSTestTestAdapterPath { get; set; }
    public string? VSTestFramework { get; set; }
    public string? VSTestPlatform { get; set; }
    public string? VSTestTestCaseFilter { get; set; }
    public string[]? VSTestLogger { get; set; }
    public bool VSTestListTests { get; set; }
    public string? VSTestDiag { get; set; }
    public string? VSTestCLIRunSettings { get; set; }
    public ITaskItem? VSTestConsolePath { get; set; }
    public ITaskItem? VSTestResultsDirectory { get; set; }
    public string? VSTestVerbosity { get; set; }
    public string[]? VSTestCollect { get; set; }
    public bool VSTestBlame { get; set; }
    public bool VSTestBlameCrash { get; set; }
    public string? VSTestBlameCrashDumpType { get; set; }
    public bool VSTestBlameCrashCollectAlways { get; set; }
    public bool VSTestBlameHang { get; set; }
    public string? VSTestBlameHangDumpType { get; set; }
    public string? VSTestBlameHangTimeout { get; set; }
    public ITaskItem? VSTestTraceDataCollectorDirectoryPath { get; set; }
    public string? VSTestArtifactsProcessingMode { get; set; }
    public string? VSTestSessionCorrelationId { get; set; }
    public bool VSTestNoLogo { get; set; }
    public override bool Execute()
    {
        Log.LogMessage(MessageImportance.High, $"PROBE-TASK {GetType().Name} {TestFileFullPath?.ItemSpec}");
        return true;
    }
}

public class VSTestTask2 : VSTestTask;

public class VSTestLogsTask : Microsoft.Build.Utilities.Task
{
    public string? LogType { get; set; }
    public string? ProjectFilePath { get; set; }
    public override bool Execute() => true;
}
