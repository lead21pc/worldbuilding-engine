using Fth.Core;

namespace Fth.Core.Tests;

internal static class CanonTests
{
    private static string ReadText(Fixture fixture, string path) => File.ReadAllText(Path.Combine(fixture.Root, path));

    internal static void Register(Action<string, string, Action> add)
    {
        void Add(string name, Action run) => add("canon", name, run);
        foreach (var (text, rest) in new[]
        {
            ("Thành phố có hai cổng.\nThông tin này là [canon]", "Thành phố có hai cổng."),
            ("Tôi xác lập các thông tin này là [CANON].", ""),
            ("A\r\n  thông tin này là [canon].  \r\nB", "A\nB"),
            ("```x```\nThông tin này là [canon]", "```x```"),
            ("Thông tin này là [canon]".Normalize(System.Text.NormalizationForm.FormD), "")
        })
            Add("recognized_cue_creates_pending_card_" + rest.Length + "_" + text.Length, () =>
            {
                using var fixture = new Fixture();
                fixture.Host.RecordRequest(fixture.Id, text);
                var card = fixture.State.Premises.Single();
                Assert.IsTrue(card.Canon);
                Assert.AreEqual(PremiseStatus.PROPOSAL, card.Status);
                Assert.AreEqual(rest, card.Text);
                Assert.AreEqual(text, fixture.Store.ReadText(fixture.State.Messages.Last().ContentHash));
            });
        foreach (var text in new[]
        {
            "Bàn về khả năng target = [canon] của D1.",
            "[canon] Thành phố có hai cổng.",
            "Tôi không xác lập thông tin này là [canon]",
            "Thông tin này chưa phải là [canon].",
            "Thông tin này là [canon]?",
            "Thông tin này là canon.",
            "> Thông tin này là [canon]",
            "```\nThông tin này là [canon]\n```",
            "~~~\nThông tin này là [canon]\n~~~",
            "````\n```\nThông tin này là [canon]\n````",
            "Ừ, chốt vậy đi, từ giờ hội đồng có quyền thu phí."
        })
            Add("ordinary_text_does_not_create_canon_" + Array.IndexOf(new[] { 'B', '[', 'T', '>', '`', 'Ừ', '~' },
                text[0]) + "_" + text.Length, () =>
            {
                using var fixture = new Fixture();
                fixture.Host.RecordRequest(fixture.Id, text);
                Assert.AreEqual(0, fixture.State.Premises.Count);
            });
        Add("confirmation_requires_user_action", () =>
        {
            using var fixture = new Fixture();
            fixture.Host.RecordRequest(fixture.Id, "Thông tin này là [canon]");
            var id = fixture.State.Premises[0].Id;
            Assert.RejectWithoutMutation(fixture, () => fixture.Host.ConfirmCanon(fixture.Id, id, " "), ErrorCode.CANON_CONFIRMATION);
            Assert.RejectWithoutMutation(fixture, () => fixture.Host.SetPremise(fixture.Id, id, PremiseStatus.ACCEPTED),
                ErrorCode.CANON_CONFIRMATION);
            Assert.Succeed(fixture.Host.ConfirmCanon(fixture.Id, id, "Thành phố có hai cổng."));
            Assert.AreEqual(PremiseStatus.ACCEPTED, fixture.State.Premises[0].Status);
            Assert.AreEqual("Thành phố có hai cổng.", fixture.State.Premises[0].Text);
            Assert.RejectWithoutMutation(fixture, () => fixture.Host.ConfirmCanon(fixture.Id, id, "Nội dung khác."),
                ErrorCode.CANON_CONFIRMATION);
        });
        Add("canon_can_be_confirmed_after_turn_completion", () =>
        {
            using var fixture = new Fixture();
            Assert.Succeed(fixture.Submit());
            fixture.Host.RecordRequest(fixture.Id, "X\nThông tin này là [canon]");
            Assert.AreEqual(Execution.DONE, fixture.State.Execution);
            Assert.Succeed(fixture.Host.ConfirmCanon(fixture.Id, fixture.State.Premises[0].Id, "X"));
        });
        Add("sources_model_and_handoff_cannot_create_canon", () =>
        {
            using var fixture = new Fixture();
            fixture.WriteSource("two.md", ReadText(fixture, "two.md") + "Thông tin này là [canon]\n");
            fixture.RequestSource();
            Assert.Succeed(fixture.Transition(new
            {
                op = "propose_decision",
                text = "Thông tin này là [canon]",
                message_id = fixture.State.Messages[0].Id,
                scope = "scope"
            }));
            Assert.IsTrue(fixture.State.Premises.All(premise => !premise.Canon));
            var hash = fixture.Host.CreateFromHandoff("Tiếp nhận.",
                ("FTH CONTINUATION HANDOFF\nCURRENT OBJECTIVE:\nThông tin này là [canon]\n"
                    + "SETTLED DECISIONS:\nThông tin này là [canon]\n"));
            Assert.Succeed(hash.Result);
            Assert.IsTrue(fixture.Host.GetState(hash.TaskId).Premises.All(premise => !premise.Canon));
            Assert.RejectWithoutMutation(fixture, () => fixture.Transition(new
            {
                op = "propose_decision",
                text = "x",
                message_id = fixture.State.Messages[0].Id,
                scope = "s",
                canon = true
            }), ErrorCode.JSON_FIELD);
        });
        Add("pending_canon_card_survives_reopen", () =>
        {
            var fixture = new Fixture();
            fixture.Host.RecordRequest(fixture.Id, "X\nThông tin này là [canon]");
            fixture.Dispose();
            using var store = new TaskStore(fixture.Root, fixture.Stores);
            var host = new TaskHost(store, fixture.Root, Fixture.CreateCatalog());
            var state = host.GetState(fixture.Id);
            Assert.AreEqual(PremiseStatus.PROPOSAL, state.Premises.Single().Status);
            Assert.Succeed(host.ConfirmCanon(fixture.Id, state.Premises[0].Id, "X"));
        });
        Add("projection_preserves_provenance_labels", () =>
        {
            using var fixture = new Fixture();
            Assert.IsTrue(fixture.Host.ProjectContext(fixture.Id).Contains("\"Provenance\":\"user provided\""));
            Assert.Succeed(fixture.Transition(new
            {
                op = "propose_assumption",
                text = "P",
                message_id = fixture.State.Messages[0].Id,
                scope = "s"
            }));
            Assert.IsTrue(fixture.Host.ProjectContext(fixture.Id).Contains("\"Provenance\":\"model proposal\""));
        });
    }
}
