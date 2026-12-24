using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Fth.Core;

public sealed class TaskState
{
    public string Id { get; set; } = Identifiers.Create();

    public long Revision { get; set; }

    public int Epoch { get; set; } = 1;

    public int Turn { get; set; } = 1;

    public string Token { get; set; } = Identifiers.Create();

    public string Objective { get; set; } = "";

    public string Scope { get; set; } = "";

    public string OutOfScope { get; set; } = "UNKNOWN";

    public string StopCondition { get; set; } = "";

    public string Stage { get; set; } = "EXPLORATION";

    public Operation Operation { get; set; }

    public Execution Execution { get; set; } = Execution.RUNNING;

    public string PauseReason { get; set; } = "";

    public int NoProgress { get; set; }

    public string CompressionPackage { get; set; } = "";

    public long LastAddition { get; set; }

    public List<UserMessage> Messages { get; set; } = [];

    public List<Requirement> Requirements { get; set; } = [];

    public List<Premise> Premises { get; set; } = [];

    public List<Claim> Claims { get; set; } = [];

    public List<Evidence> Evidence { get; set; } = [];

    public List<ControlRoot> ControlRoots { get; set; } = [];

    public List<ControlRoot> Pins { get; set; } = [];

    public List<string> ActiveControls { get; set; } = [];

    public List<Grant> Grants { get; set; } = [];

    public List<ReleaseRecord> Releases { get; set; } = [];

    public List<Answer> Answers { get; set; } = [];

    public Dictionary<string, string> ImportedInformation { get; set; } = [];

    public List<string> Unknown { get; set; } = [];

    public List<string> Warnings { get; set; } = [];

    public Dictionary<string, string> ModuleHeaders { get; set; } = [];
}
