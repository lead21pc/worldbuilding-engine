"""Mutate each invariant in an isolated FTH_TEST_TEMP copy without modifying working sources."""
import json
import os
import re
from pathlib import Path
import shutil
import subprocess
import time
import uuid
import sys

sys.stdout.reconfigure(encoding="utf-8")

root = Path(__file__).resolve().parents[1]
temporary = Path(os.environ["FTH_TEST_TEMP"]).resolve()
copy_root = temporary / ("mutations-" + uuid.uuid4().hex)
copy_root.mkdir(parents=True)
for folder in ("src", "tests", "examples"):
    shutil.copytree(root / folder, copy_root / folder, ignore=shutil.ignore_patterns("bin", "obj", "__pycache__"))
environment = os.environ.copy()
environment.update(DOTNET_CLI_HOME=str(temporary / "dotnet-home"), DOTNET_SKIP_FIRST_TIME_EXPERIENCE="1",
                   DOTNET_CLI_TELEMETRY_OPTOUT="1", TEMP=str(temporary), TMP=str(temporary))
project = copy_root / "tests/Fth.Core.Tests/Fth.Core.Tests.csproj"
assembly = copy_root / "tests/Fth.Core.Tests/bin/Release/net10.0/Fth.Core.Tests.dll"

def run(arguments):
    return subprocess.run(arguments, cwd=copy_root, env=environment, text=True, encoding="utf-8", errors="replace", capture_output=True, timeout=45)

def build():
    result = run(["dotnet", "build", str(project), "-c", "Release", "--no-restore", "-warnaserror"])
    if result.returncode:
        raise RuntimeError("Isolated build failed:\n" + result.stdout + result.stderr)

restored = run(["dotnet", "restore", str(project), "--locked-mode", "--source", environment["NUGET_PACKAGES"], "-p:NuGetAudit=false"])
if restored.returncode:
    raise RuntimeError(restored.stdout + restored.stderr)
build()

mutations = [('revision',
  'TaskHost.cs',
  'if (state.Revision != revision)',
  'if (state.Revision != revision && revision < 0)',
  'protocol/revision_and_token_must_match'),
 ('token',
  'TaskHost.cs',
  'if (state.Token != token)',
  'if (state.Token != token && token.Length == 0)',
  'protocol/revision_and_token_must_match'),
 ('model_accepted',
  'TaskHost.cs',
  'if (status is ClaimStatus.ACCEPTED or ClaimStatus.DECIDED',
  'if (status is ClaimStatus.DECIDED',
  'protocol/model_cannot_assign_accepted'),
 ('gap',
  'TaskHost.cs',
  'if (requirement.Kind == RequirementKind.DECISION_GAP && outcome != "UNKNOWN_PRESERVED")',
  'if (requirement.Kind == RequirementKind.DECISION_GAP && outcome != "UNKNOWN_PRESERVED" && outcome.Length == 0)',
  'protocol/only_user_can_close_decision_gap'),
 ('freshness',
  'TaskHost.Submission.cs',
  'if (corpus.ComputeCurrentHash(evidence.Path) != evidence.SourceHash)',
  'if (corpus.ComputeCurrentHash(evidence.Path) != evidence.SourceHash && evidence.SourceId.Length == 0)',
  'evidence/submission_checks_freshness_of_afm_002'),
 ('open_requirements',
  'TaskHost.Submission.cs',
  'if (!declared.ToHashSet().SetEquals(open.Select(requirement => requirement.Id)))',
  'if (declared.Count < 0 && !declared.ToHashSet().SetEquals(open.Select(requirement => requirement.Id)))',
  'protocol/submission_declares_all_open_requirements'),
 ('INSTITUTIONS',
  'TaskHost.Submission.cs',
  'if (claim.Status == ClaimStatus.STALE || claim.ReviewedRevision < state.LastAddition)',
  'if (claim.Status == ClaimStatus.STALE)',
  'state/new_control_requires_claim_review'),
 ('archive',
  'SafePaths.cs',
  'part.Equals("Source_Archive", StringComparison.OrdinalIgnoreCase)',
  'part.Equals("Source_Archive_DISABLED", StringComparison.OrdinalIgnoreCase)',
  'paths/invalid_paths_are_rejected_and_valid_paths_resolve'),
 ('blob_hash',
  'TaskStore.cs',
  'if (bytes is null || Codec.ComputeHash(bytes) != hash)',
  'if (bytes is null)',
  'store/blob_read_verifies_hash'),
 ('pin',
  'TaskHost.cs',
  'if (state.Pins.Any(control => control.Id == id))',
  'if (state.Pins.Any(control => control.Id == id) && id.Length == 0)',
  'state/model_cannot_release_user_pin'),
 ('canon_click',
  'TaskHost.UserActions.cs',
  'if (premise.Canon && status == PremiseStatus.ACCEPTED)',
  'if (premise.Canon && status == PremiseStatus.ACCEPTED && premise.Text.Length < 0)',
  'canon/confirmation_requires_user_action'),
 ('canon_anchor', 'CanonCue.cs', 'l\xe0 \\[canon\\]\\s*\\.?\\s*$"', 'l\xe0 \\[canon\\]"', 'canon/ordinary_text_does_not_create_canon_'),
 ('premise_pending',
  'TaskHost.Submission.cs',
  'if (pending.Length > 0 && state.Operation',
  'if (pending.Length < 0 && state.Operation',
  'state/authoring_requires_accepted_premises'),
 ('answer_inherited',
  'TaskHost.cs',
  '!evidenceIds.Contains(dependencyId) || live.Contains(dependencyId)',
  'true',
  'evidence/previous_answer_requires_current_epoch_sources'),
 ('history_mask',
  'TaskHost.cs',
  'if (hidden.Count > 0)\n            MaskHistory(state);',
  '',
  'evidence/expired_history_masks_model_text'),
 ('history_answer',
  'TaskHost.Submission.cs',
  'MaskHistory(shown, UserText.HistoryMask);',
  '_ = shown;',
  'evidence/expired_history_is_masked_in_answer'),
 ('history_epoch',
  'TaskHost.UserActions.cs',
  'if (IsReadingHistory(state))\n            BeginEpoch(state);',
  'if (state.Epoch < 0) BeginEpoch(state);',
  'state/followup_starts_epoch_after_history_permission_expires'),
 ('tool_isolation',
  'Model/ClaudeCliSession.cs',
  'if (tools is null || tools.Any(tool => tool != OutputTool)',
  'if (tools is null',
  'model/cli_rejects_extra_tool'),
 ('environment_filter',
  'Model/ClaudeCliSession.cs',
  'start.Environment.Clear();',
  '',
  'model/cli_receives_isolation_arguments_and_filtered_environment'),
 ('rejection_limit',
  'Model/TurnRunner.cs',
  'if (rejections >= MaxConsecutiveRejections)',
  'if (rejections >= MaxConsecutiveRejections * 100)',
  'model/repeated_rejections_pause_without_answer')]
records = []
started = time.monotonic()
for name, file, original, changed, case in mutations:
    source = copy_root / "src/Fth.Core" / file
    data = source.read_text(encoding="utf-8")
    tokens = re.findall(r'"(?:\\.|[^"\\])*"|[^\W\d]\w*|\d+|[^\s]', original)
    pattern = r"\s*".join(re.escape(token) for token in tokens)
    matches = list(re.finditer(pattern, data))
    if len(matches) != 1:
        raise RuntimeError("Mutation anchor is not unique: " + name)
    baseline = run(["dotnet", str(assembly), "--only", case])
    if baseline.returncode:
        raise RuntimeError("Baseline case failed: " + baseline.stdout + baseline.stderr)
    try:
        source.write_text(data[:matches[0].start()] + changed + data[matches[0].end():], encoding="utf-8")
        build()
        mutant = run(["dotnet", str(assembly), "--only", case])
        killed = mutant.returncode != 0 and ("FAIL " + case) in mutant.stdout
        records.append(dict(rule=name, case=case, baseline_exit=baseline.returncode, mutant_exit=mutant.returncode, detected=killed))
        (copy_root / (name + ".log")).write_text(mutant.stdout + mutant.stderr, encoding="utf-8")
        print(("DETECTED " if killed else "SURVIVED ") + name, flush=True)
    finally:
        source.write_text(data, encoding="utf-8")
    build()

final = run(["dotnet", str(assembly)])
(copy_root / "restored-suite.log").write_text(final.stdout + final.stderr, encoding="utf-8")
report = dict(mutations=records, restored_suite_exit=final.returncode, elapsed_seconds=round(time.monotonic() - started, 2), location=str(copy_root))
(copy_root / "results.json").write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
print(json.dumps(report, ensure_ascii=False, indent=2))
raise SystemExit(0 if all(record["detected"] for record in records) and final.returncode == 0 else 1)
