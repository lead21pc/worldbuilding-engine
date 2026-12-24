using System.Text.Json;

namespace Fth.Core.Tests;

internal static class PrivateControlTests
{
    private const string Harbor = """
        {"conditions":{"tide_material":"Tides decide the reasoning."},"controls":[{"id":"HARBOR","payload_reference":"HARBOR.md",
        "include_trigger":"Ports matter.","exclude_trigger":"Only mentioned.","hard_requires":["STRUCTURE_AGENCY"],
        "conditional_requires":[{"when":"tide_material","target":"ECONOMY"}]}]}
        """;

    internal static void Register(Action<string, string, Action> add)
    {
        add("private_control", "missing_or_empty_folder_uses_built_in_controls", () =>
        {
            using var fixture = new Fixture();
            var folder = Path.Combine(fixture.Home, "controls");
            Assert.AreEqual(8, ControlCatalog.Load(folder).Controls.Count);
            Directory.CreateDirectory(folder);
            var catalog = ControlCatalog.Load(folder);
            Assert.AreEqual(8, catalog.Controls.Count);
            Assert.AreEqual(0, catalog.PrivateIds.Count);
        });
        add("private_control", "private_control_is_delivered_with_its_dependencies", () =>
        {
            using var fixture = new Fixture();
            var catalog = ControlCatalog.Load(Write(fixture, Harbor, ("HARBOR.md", "Private text.")));
            Assert.IsTrue(catalog.PrivateIds.SequenceEqual(["HARBOR"]));
            Assert.AreEqual(9, catalog.Controls.Count);
            var (host, id) = Start(fixture, catalog);
            Assert.IsTrue(host.GetState(id).ActiveControls.ToHashSet().SetEquals(["HARBOR", "STRUCTURE_AGENCY", "ECONOMY"]));
            Assert.IsTrue(host.ProjectContext(id).Contains("Private text."));
        });
        add("private_control", "edited_control_replaces_the_old_text", () =>
        {
            using var fixture = new Fixture();
            var folder = Write(fixture, Harbor, ("HARBOR.md", "Old text."));
            var (_, id) = Start(fixture, ControlCatalog.Load(folder));
            File.WriteAllText(Path.Combine(folder, "HARBOR.md"), "New text.");
            var host = new TaskHost(fixture.Store, fixture.Root, ControlCatalog.Load(folder));
            Resume(host, id);
            Assert.Succeed(host.RedeliverSources(id));
            var context = host.ProjectContext(id);
            Assert.IsTrue(context.Contains("New text.") && !context.Contains("Old text."));
        });
        add("private_control", "removed_control_blocks_the_task_but_keeps_it_readable", () =>
        {
            using var fixture = new Fixture();
            var folder = Write(fixture, Harbor, ("HARBOR.md", "Private text."));
            var (_, id) = Start(fixture, ControlCatalog.Load(folder));
            Directory.Delete(folder, true);
            var host = new TaskHost(fixture.Store, fixture.Root, ControlCatalog.Load(folder));
            Resume(host, id);
            var result = host.RedeliverSources(id);
            Assert.IsTrue(result.Errors.Single().Code == ErrorCode.CONTROL_INVALID);
            Assert.IsTrue(host.GetState(id).ActiveControls.Contains("HARBOR"));
        });
        add("private_control", "faults_name_the_part_and_stop_the_load", () =>
        {
            using var fixture = new Fixture();
            void Reject(string part, string? catalog, params (string, string)[] files)
            {
                try
                {
                    ControlCatalog.Load(Write(fixture, catalog, files));
                }
                catch (CoreException exception)
                {
                    Assert.AreEqual(ErrorCode.PRIVATE_CONTROLS_INVALID, exception.Code);
                    Assert.AreEqual(part, exception.Parameter);
                    return;
                }

                throw new Exception("Accepted a faulty folder: " + part);
            }

            var file = ("HARBOR.md", "x");
            Reject("catalog.json", null, file);
            Reject("catalog.json", "not json", file);
            Reject("HARBOR", Harbor);
            Reject("EXTRA.md", Harbor, file, ("EXTRA.md", "x"));
            Reject("GHOST", Harbor.Replace("ECONOMY", "GHOST"), file);
            Reject("ECONOMY", Harbor.Replace("HARBOR", "ECONOMY"), ("ECONOMY.md", "x"));
            Reject("war", Harbor.Replace("\"tide_material\":\"Tides decide the reasoning.\"", "\"war\":1"), file);
            Reject("economic_mechanism_material", Harbor.Replace("tide_material", "economic_mechanism_material"), file);
            Reject("HARBOR", Harbor.Replace("HARBOR.md", "../HARBOR.md"), file);
            Reject("HARBOR", Harbor.Replace("\"include_trigger\"", "\"payload_sha256\":\"0\",\"include_trigger\""), file);
        });
    }

    private static string Write(Fixture fixture, string? catalog, params (string Name, string Text)[] files)
    {
        var folder = Path.Combine(fixture.Home, "controls");
        if (Directory.Exists(folder))
            Directory.Delete(folder, true);
        Directory.CreateDirectory(folder);
        if (catalog is not null)
            File.WriteAllText(Path.Combine(folder, "catalog.json"), catalog);
        foreach (var (name, text) in files)
            File.WriteAllText(Path.Combine(folder, name), text);
        return folder;
    }

    private static (TaskHost Host, string Id) Start(Fixture fixture, ControlCatalog catalog)
    {
        var host = new TaskHost(fixture.Store, fixture.Root, catalog);
        var id = host.CreateTask("x");
        var state = host.GetState(id);
        Assert.Succeed(host.Transition(id, JsonSerializer.Serialize(new
        {
            base_revision = state.Revision,
            context_token = state.Token,
            ops = new[] { new { op = "need_control", id = "HARBOR", reason = "x" } }
        })));
        return (host, id);
    }

    // A new host marks a task that was running as interrupted.
    private static void Resume(TaskHost host, string id)
    {
        if (host.GetState(id).Execution != Execution.RUNNING)
            Assert.Succeed(host.Resume(id));
    }
}
