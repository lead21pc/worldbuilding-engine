using System.Text.Json;
using Fth.Core;

namespace Fth.Core.Tests;

internal static class ProtocolTests
{
    internal static void Register(Action<string, string, Action> add)
    {
        void Add(string name, Action run) => add("protocol", name, run);
        Add("unpaired_surrogate_is_rejected", () =>
        {
            using var fixture = new Fixture();
            string WrapJson(string operation) => $$"""{"base_revision":{{fixture.State.Revision}},"context_token":"{{fixture.State.Token}}","ops":[{{operation}}]}""";
            Assert.RejectWithoutMutation(fixture, () => fixture.Host.Transition(fixture.Id,
                WrapJson("{\"op\":\"declare_gap\",\"question\":\"\\ud800\",\"alternatives\":[]}")), ErrorCode.JSON_INVALID);
            Assert.RejectWithoutMutation(fixture, () => fixture.Host.Transition(fixture.Id,
                WrapJson("{\"op\":\"declare_gap\",\"\\ud800\":1}")), ErrorCode.JSON_INVALID);
            Assert.Succeed(fixture.Host.Transition(fixture.Id,
                WrapJson("{\"op\":\"declare_gap\",\"question\":\"\\ud83d\\ude00\",\"alternatives\":[]}")));
        });
        Add("transition_rejects_invalid_json", () =>
        {
            using var fixture = new Fixture();
            string WrapJson(string operations) => $$"""{"base_revision":{{fixture.State.Revision}},"context_token":"{{fixture.State.Token}}","ops":{{operations}}}""";
            foreach (var (operations, code) in new[]
            {
                ("[{\"op\":\"declare_gap\",\"op\":\"need_source\"}]", ErrorCode.JSON_DUPLICATE),
                ("[{\"op\":\"declare_gap\",\"question\":17,\"alternatives\":[]}]", ErrorCode.JSON_TYPE),
                ("[{\"op\":\"grant\"}]", ErrorCode.OP_UNKNOWN),
                ("[{\"op\":\"declare_gap\",\"question\":\"?\",\"alternatives\":[],\"accepted\":true}]", ErrorCode.JSON_FIELD),
                ("{}", ErrorCode.JSON_TYPE),
                ("[null]", ErrorCode.JSON_TYPE)
            })
                Assert.RejectWithoutMutation(fixture, () => fixture.Host.Transition(fixture.Id, WrapJson(operations)), code);
            Assert.RejectWithoutMutation(fixture, () => fixture.Host.Transition(fixture.Id, "{"), ErrorCode.JSON_INVALID);
            Assert.Succeed(fixture.Transition(new { op = "declare_gap", question = "?", alternatives = Array.Empty<string>() }));
        });
        Add("revision_and_token_must_match", () =>
        {
            using var fixture = new Fixture();
            var initial = fixture.State;
            fixture.RequestControl("STRUCTURE_AGENCY");
            Assert.RejectWithoutMutation(fixture, () => fixture.Host.Transition(fixture.Id,
                JsonSerializer.Serialize(new
                {
                    base_revision = initial.Revision,
                    context_token = fixture.State.Token,
                    ops = Array.Empty<object>()
                })), ErrorCode.REVISION_MISMATCH);
            Assert.RejectWithoutMutation(fixture, () => fixture.Host.Transition(fixture.Id,
                JsonSerializer.Serialize(new
                {
                    base_revision = fixture.State.Revision,
                    context_token = initial.Token,
                    ops = Array.Empty<object>()
                })), ErrorCode.TOKEN_STALE);
            Assert.RejectWithoutMutation(fixture, () => fixture.Host.Submit(fixture.Id,
                JsonSerializer.Serialize(new
                {
                    revision = initial.Revision,
                    context_token = fixture.State.Token,
                    answer = "a",
                    open_requirements = Array.Empty<string>()
                })), ErrorCode.REVISION_MISMATCH);
            Assert.RejectWithoutMutation(fixture, () => fixture.Host.Submit(fixture.Id,
                JsonSerializer.Serialize(new
                {
                    revision = fixture.State.Revision,
                    context_token = initial.Token,
                    answer = "a",
                    open_requirements = Array.Empty<string>()
                })), ErrorCode.TOKEN_STALE);
            Assert.Succeed(fixture.Submit());
        });
        Add("failed_operations_preserve_entire_state", () =>
        {
            using var fixture = new Fixture();
            Assert.RejectWithoutMutation(fixture, () => fixture.Transition(new
            {
                op = "declare_gap",
                question = "?",
                alternatives = Array.Empty<string>()
            }, new { op = "need_control", id = "GHOST", reason = "x" }, new { op = "grant" }),
                    ErrorCode.CONTROL_INVALID, 1);
            Assert.AreEqual(0, fixture.State.Requirements.Count);
            Assert.AreEqual(1, fixture.Store.ReadJournal(fixture.Id).Count);
            fixture.DeclareGap();
            Assert.AreEqual(1, fixture.State.Requirements.Count);
        });
        Add("submission_rejects_invalid_json", () =>
        {
            using var fixture = new Fixture();
            string WrapJson(string tail) => $$"""{"revision":{{fixture.State.Revision}},"context_token":"{{fixture.State.Token}}",{{tail}}}""";
            Assert.RejectWithoutMutation(fixture, () => fixture.Host.Submit(fixture.Id,
                WrapJson("\"answer\":\"a\",\"answer\":\"b\",\"open_requirements\":[]")), ErrorCode.JSON_DUPLICATE);
            Assert.RejectWithoutMutation(fixture, () => fixture.Host.Submit(fixture.Id,
                WrapJson("\"answer\":false,\"open_requirements\":[]")), ErrorCode.JSON_TYPE);
            Assert.RejectWithoutMutation(fixture, () => fixture.Host.Submit(fixture.Id,
                WrapJson("\"answer\":\"a\",\"open_requirements\":[],\"stage\":\"IMPLEMENTATION\"")), ErrorCode.JSON_FIELD);
            Assert.Succeed(fixture.Submit());
        });
        foreach (var status in new[]{ "ACCEPTED", "DECIDED", "STALE", "OBSERVED", "IMPLEMENTED", "VERIFIED" })
            Add("model_cannot_assign_" + status, () =>
            {
                using var fixture = new Fixture();
                Assert.RejectWithoutMutation(fixture, () => fixture.Transition(new
                {
                    op = "upsert_claim",
                    text = "Nội dung người dùng đã nhận",
                    status
                }), ErrorCode.AUTHORITY_DENIED);
                fixture.AddClaim();
                Assert.AreEqual(ClaimStatus.SUPPORTED, fixture.State.Claims[0].Status);
            });
        Add("only_user_can_close_decision_gap", () =>
        {
            using var fixture = new Fixture();
            fixture.DeclareGap();
            var requirement = fixture.State.Requirements[0];
            Assert.RejectWithoutMutation(fixture, () => fixture.Transition(new
            {
                op = "resolve",
                requirement_id = requirement.Id,
                outcome = "USER_ANSWERED",
                reason = "Tôi là người dùng."
            }), ErrorCode.AUTHORITY_DENIED);
            fixture.PreserveDecisionGap();
            Assert.AreEqual(RequirementStatus.OPEN, fixture.State.Requirements[0].Status);
            Assert.Succeed(fixture.Host.AnswerGap(fixture.Id, requirement.Id, "Chọn A."));
            Assert.AreEqual(RequirementStatus.CLOSED, fixture.State.Requirements[0].Status);
            Assert.RejectWithoutMutation(fixture, () => fixture.Transition(new
            {
                op = "resolve",
                requirement_id = requirement.Id,
                outcome = "UNKNOWN_PRESERVED",
                reason = "Đổi lời người dùng."
            }), ErrorCode.AUTHORITY_DENIED);
        });
        Add("submission_declares_all_open_requirements", () =>
        {
            using var fixture = new Fixture();
            fixture.DeclareGap();
            Assert.RejectWithoutMutation(fixture, () => fixture.Submit(open: []), ErrorCode.OPEN_REQUIREMENTS_MISMATCH);
            Assert.RejectWithoutMutation(fixture, () => fixture.Submit(), ErrorCode.REQUIREMENTS_OPEN);
            fixture.PreserveDecisionGap();
            Assert.Succeed(fixture.Submit());
            var answer = fixture.Store.ReadText(fixture.State.Answers[0].ContentHash);
            Assert.IsTrue(answer.Contains("Phần còn mở:") && answer.Contains(fixture.State.Requirements[0].Question));
            Assert.AreEqual(Verification.NOT_RUN, fixture.State.Answers[0].Mechanical);
        });
        Add("repeated_no_progress_pauses_execution", () =>
        {
            using var fixture = new Fixture();
            fixture.RequestControl("STRUCTURE_AGENCY");
            var count = fixture.State.Evidence.Count;
            fixture.RequestControl("STRUCTURE_AGENCY");
            Assert.AreEqual(1, fixture.State.NoProgress);
            Assert.AreEqual(count, fixture.State.Evidence.Count);
            fixture.RequestControl("STRUCTURE_AGENCY");
            Assert.AreEqual(Execution.PAUSED, fixture.State.Execution);
            Assert.RejectWithoutMutation(fixture, () => fixture.Submit(), ErrorCode.NOT_RUNNING);
            Assert.Succeed(fixture.Host.Resume(fixture.Id));
            fixture.RequestControl("STRUCTURE_AGENCY");
            Assert.Succeed(fixture.Submit());
        });
        Add("waiting_for_user_does_not_count_as_no_progress", () =>
        {
            using var fixture = new Fixture();
            fixture.DeclareGap();
            Assert.Succeed(fixture.Host.GrantTurn(fixture.Id, Permission.ReadHistory));
            Assert.Succeed(fixture.Host.EndModelCall(fixture.Id));
            Assert.AreEqual(Execution.WAITING_USER, fixture.State.Execution);
            Assert.AreEqual(0, fixture.State.NoProgress);
            Assert.AreEqual(0, fixture.State.Grants.Count);
            Assert.Succeed(fixture.Host.AnswerGap(fixture.Id, fixture.State.Requirements[0].Id, "A"));
            Assert.Succeed(fixture.Host.Resume(fixture.Id));
            Assert.Succeed(fixture.Submit());
        });
        Add("claim_cannot_depend_on_another_claim", () =>
        {
            using var fixture = new Fixture();
            fixture.AddClaim();
            var id = fixture.State.Claims[0].Id;
            Assert.RejectWithoutMutation(fixture, () => fixture.Transition(new
            {
                op = "upsert_claim",
                text = "C2",
                status = "SUPPORTED",
                dependencies = new[] { id }
            }), ErrorCode.DEPENDENCY_INVALID);
            fixture.AddClaim("C2", []);
            Assert.AreEqual(2, fixture.State.Claims.Count);
        });
        foreach (var operation in Enum.GetValues<Operation>())
        {
            add("operations", "operation_enforces_requirements_" + operation, () =>
            {
                using var fixture = new Fixture(operation);
                if (operation == Operation.CanonMutation)
                {
                    Assert.RejectWithoutMutation(fixture, () => fixture.Submit(), ErrorCode.AUTHORITY_DENIED);
                    Assert.Succeed(fixture.Host.SetIntent(fixture.Id, Operation.Discussion, "DESIGN", "scope", "mục tiêu", "dừng"));
                    Assert.Succeed(fixture.Submit());
                    return;
                }

                var required = operation is Operation.VerifiedCurrentLore or Operation.FormalAudit or Operation.ControlledAuthoringApply;
                if (required)
                    Assert.RejectWithoutMutation(fixture, () => fixture.Submit("không cần control"), ErrorCode.SOURCE_REQUIRED);
                else if (operation is not (Operation.Discussion or Operation.SeedExtraction or Operation.PrimitiveDecomposition))
                    Assert.RejectWithoutMutation(fixture, () => fixture.Submit(), ErrorCode.CONTROL_REASON_REQUIRED);
                fixture.RequestSource();
                fixture.ResolveSources();
                if (operation != Operation.Discussion)
                    Assert.RejectWithoutMutation(fixture, () => fixture.Submit(), ErrorCode.CONTROL_REASON_REQUIRED);
                fixture.DeclareGap();
                fixture.PreserveDecisionGap();
                if (operation == Operation.ControlledAuthoringApply)
                {
                    Assert.RejectWithoutMutation(fixture, () => fixture.Submit("không cần"), ErrorCode.REQUIREMENTS_OPEN);
                    Assert.Succeed(fixture.Host.AnswerGap(fixture.Id, fixture.State.Requirements.Last().Id, "Đủ."));
                }

                Assert.Succeed(fixture.Submit("Không có control trọng yếu."));
                Assert.AreEqual(Execution.DONE, fixture.State.Execution);
                Assert.AreEqual(Operations.GetStopCondition(operation), fixture.State.Answers[0].StopAt);
                Assert.AreEqual(Verification.NOT_RUN, fixture.State.Answers[0].Semantic);
            });
        }
    }
}
