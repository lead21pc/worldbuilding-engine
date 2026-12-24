using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Fth.Core;

namespace Fth.Core.Tests;

internal sealed class Fixture : IDisposable
{
    internal string Home { get; }

    internal string Root => Path.Combine(Home, "corpus");

    internal string Stores => Path.Combine(Home, "stores");

    internal TaskStore Store { get; }

    internal TaskHost Host { get; }

    internal string Id { get; }

    internal static string TemporaryDirectory => Path.GetFullPath(Environment.GetEnvironmentVariable("FTH_TEST_TEMP")
        ?? throw new InvalidOperationException("FTH_TEST_TEMP is not set"));

    internal Fixture(Operation operation = Operation.Discussion, int budget = 4_000_000, string? home = null)
    {
        Home = home ?? Path.Combine(TemporaryDirectory, "case-" + Guid.NewGuid().ToString("N"));
        SeedCorpus(Home);
        Store = new(Root, Stores, true);
        Host = new(Store, Root, CreateCatalog(), budget);
        Id = Host.CreateTask("Không nhận phương án này; chỉ thảo luận.", operation, "scope", "mục tiêu", "trả lời");
    }

    internal static void SeedCorpus(string home)
    {
        Directory.CreateDirectory(Path.Combine(home, "corpus"));
        void Write(string name, string text) => File.WriteAllText(Path.Combine(home, "corpus", name), text, new UTF8Encoding(false));
        Write("00_AETHERFIRE_CONSOLIDATION_INDEX.md",
            ("<!-- BEGIN GENERATED MODULE CATALOG -->\n| `AFM-001` | `one.md` |\n"
                + "| `AFM-002` | `two.md` |\n<!-- END GENERATED MODULE CATALOG -->\n"));
        Write("one.md", ("> Module ID: `AFM-001`\n> Runtime role: `CURRENT_SOURCE`\n> Domain / Scope: một\n"
            + "> MODULE_REQUIRES: [`AFM-002`]\n## Nội dung\nNguồn một.\n"));
        Write("two.md", ("> Module ID: `AFM-002`\n> Runtime role: `CURRENT_SOURCE`\n> Domain / Scope: hai\n"
            + "## Nội dung\nNguồn hai.\n"));
        Write("92_OPEN_ISSUES_CURRENT.md", IssueText);
        Write("90_DESIGN_HISTORY_AND_RECONSIDERATIONS.md", "Lịch sử, không cấp quyền.\n");
        Write("93_SUPERSEDED_IDEAS.md", "Ý đã bị thay.\n");
        Write("91_RECONCILIATION_RECORD.md", "Đối chiếu hiện hành.\n");
    }

    internal const string IssueText = ("<!-- FTH92 BEGIN document:92 -->\n<!-- FTH92 NOTE Ghi chú -->\n"
        + "<!-- FTH92 CONTRACT GROUP_CLOSURE_V1 -->\n<!-- FTH92 CONTEXT constraint:common -->\n"
            + "<!-- FTH92 BEGIN constraint:common -->\nRàng buộc chung.\n"
                + "<!-- FTH92 END constraint:common -->\n<!-- FTH92 BEGIN group:alpha -->\n"
                    + "<!-- FTH92 REQUIRE index:beta -->\nNhóm A.\n<!-- FTH92 END group:alpha -->\n"
                        + "<!-- FTH92 BEGIN index:beta -->\nMục B.\n<!-- FTH92 END index:beta -->\n"
                            + "<!-- FTH92 BEGIN group:other -->\nKhông thuộc closure.\n<!-- FTH92 END group:other -->\n"
                                + "<!-- FTH92 END document:92 -->\n");

    internal static ControlCatalog CreateCatalog(bool badHash = false, bool cycle = false, bool unknown = false)
    {
        var payload = new Dictionary<string, byte[]>
        {
            ["m"] = Codec.Utf8.GetBytes("STRUCTURE_AGENCY nguyên văn"),
            ["u"] = Codec.Utf8.GetBytes("STAGE nguyên văn"),
            ["w"] = Codec.Utf8.GetBytes("INSTITUTIONS nguyên văn")
        };
        object CreateControl(string id, string payloadReference, string[] hard, object[] conditional) => new
        {
            id,
            payload_reference = payloadReference,
            payload_sha256 = badHash ? "BAD" : Codec.ComputeHash(payload[payloadReference]),
            hard_requires = hard,
            conditional_requires = conditional
        };
        var json = JsonSerializer.Serialize(new
        {
            conditions = new { material = "trọng yếu" },
            controls = new[] { CreateControl("STRUCTURE_AGENCY", "m",
            cycle ? ["INSTITUTIONS"] : [], []), CreateControl("STAGE", "u", [], [new { when = "material", target = unknown ? "GHOST" : "STRUCTURE_AGENCY" }]),
                CreateControl("INSTITUTIONS", "w", ["STRUCTURE_AGENCY"], []) }
        });
        return new(json, payload);
    }

    internal TaskState State => Host.GetState(Id);

    internal Result Transition(params object[] operations) => Host.Transition(Id,
        JsonSerializer.Serialize(new { base_revision = State.Revision, context_token = State.Token, ops = operations }));

    internal Result Submit(string? reason = null, string[]? open = null) => Host.Submit(Id,
        JsonSerializer.Serialize(new
        {
            revision = State.Revision,
            context_token = State.Token,
            answer = "Câu trả lời có giới hạn.",
            open_requirements = open
                ?? State.Requirements.Where(requirement => requirement.Status != RequirementStatus.CLOSED)
                    .Select(requirement => requirement.Id).ToArray(),
            no_control_reason = reason ?? ""
        }));

    internal void RequestSource(string id = "AFM-001") => Assert.Succeed(Transition(new
    {
        op = "need_source",
        source_id = id,
        question = "Cần " + id
    }));

    internal void ResolveSources()
    {
        foreach (var requirement in State.Requirements.Where(requirement => requirement.Kind == RequirementKind.SOURCE_NEED
            && requirement.Status == RequirementStatus.DELIVERED))
            Assert.Succeed(Transition(new { op = "resolve", requirement_id = requirement.Id, outcome = "SATISFIED", reason = "Đã giao." }));
    }

    internal void DeclareGap() => Assert.Succeed(Transition(new
    {
        op = "declare_gap",
        question = "Chọn nhánh nào?",
        alternatives = new[] { "A", "B" }
    }));

    internal void PreserveDecisionGap() => Assert.Succeed(Transition(new
    {
        op = "resolve",
        requirement_id = State.Requirements.Last(requirement => requirement.Kind == RequirementKind.DECISION_GAP).Id,
        outcome = "UNKNOWN_PRESERVED",
        reason = "Chờ người dùng."
    }));

    internal void RequestControl(string id) => Assert.Succeed(Transition(new { op = "need_control", id, reason = "Trọng yếu." }));

    internal void AddClaim(string text = "Kết luận", string[]? dependencies = null)
    {
        if (dependencies is null)
            Assert.Succeed(Transition(new { op = "upsert_claim", text, status = "SUPPORTED" }));
        else
            Assert.Succeed(Transition(new { op = "upsert_claim", text, status = "SUPPORTED", dependencies = dependencies }));
    }

    internal void ReviewClaims()
    {
        foreach (var claim in State.Claims.Where(claim => !claim.Retracted))
            Assert.Succeed(Transition(new
            {
                op = "upsert_claim",
                id = claim.Id,
                text = claim.Text,
                status = "SUPPORTED",
                dependencies = claim.Dependencies
            }));
    }

    internal void WriteSource(string path, string text) => File.WriteAllText(Path.Combine(Root, path), text, new UTF8Encoding(false));

    public void Dispose() => Store.Dispose();
}
