# Documentation Index

133 documents live in `docs/`, plus 23 at the repository root. This is the table of contents.
Issued project documents that live outside `docs/` are indexed here too — see
*KUT mobilisation pack* below.

**How to read a doc's status.** Most files here are point-in-time artefacts, not living
specification. Before acting on one, check its date and whether it says *plan/prompt/proposal*
(intent — may never have shipped) or *guide/runbook* (describes shipped behaviour). Where several
documents cover one topic, the **current** one is marked ✅ and the superseded ones ⛔ below.

## Start here

| Doc | What it is |
|---|---|
| [`../CLAUDE.md`](../CLAUDE.md) | Architecture, command catalogue, conventions, and the dated codebase review. The onboarding surface. |
| [`CHANGELOG.md`](CHANGELOG.md) | Phase-by-phase history. Append completed work here. |
| [`ROADMAP.md`](ROADMAP.md) | Open gaps and future work. The living backlog. |
| [`SYSTEM_STATUS.md`](SYSTEM_STATUS.md) | What has been runtime-verified vs. written-but-unrun. |
| [`TAGGING_ACCURACY_TEST_PROTOCOL.md`](TAGGING_ACCURACY_TEST_PROTOCOL.md) | ✅ **Current.** Revit tests for the TAGACC-1..15 tagging fixes: the automated smoke tests, the two-user worksharing check, and the Tag Rules settings. Method only; results go in `ROADMAP.md`. |
| [`WORKLOG_TAGGING.md`](WORKLOG_TAGGING.md) | ✅ **Current.** The running worklog of the tagging review-and-fix loop: resume point, hand-done Revit steps, NEEDS REVIT CHECK, decisions, open findings. |
| [`DATA_SCHEMAS.md`](DATA_SCHEMAS.md) | ✅ **Current.** How to change a data file and its schema together: `tools/data_schemas.json`, the validator, its CI gate. |
| [`WORKLOG_DATA_SCHEMAS.md`](WORKLOG_DATA_SCHEMAS.md) | ✅ **Current.** The data-schema drift review (DSCH): per-round findings and fixes, decisions, files owned by other PRs, NEEDS REVIT CHECK. |
| [`reference/README.md`](reference/README.md) | ✅ **Current.** Reference data moved out of `StingTools/Data/` because no plugin code reads it (alert routing design, US preset overlay example, legionella report outline). |
| [`TAGGING_LOOP_RUNNER.md`](TAGGING_LOOP_RUNNER.md) | ✅ **Current.** Paste-in prompt for the next tagging loop: remaining items (TAGFAM-9b style writers, DRAW-9b stamps, spot-slope fixture, config seams, auto-load, re-timing) run as at least three fix-and-recheck rounds. |
| [`TAG_TEST_PROTOCOL.md`](TAG_TEST_PROTOCOL.md) | The five Revit tests that close Phases 287-293, with where each button is. Method only; results go in `ROADMAP.md`. |
| [`TESTING_GUIDE.md`](TESTING_GUIDE.md) | How to test the plugin and server. |

## Folder structure & ISO 19650 consolidation

| Doc | Status |
|---|---|
| [`FOLDER_STRUCTURE_REVIEW_2026-08.md`](FOLDER_STRUCTURE_REVIEW_2026-08.md) | ✅ **Current.** Aug 2026 re-measure; drove the folder fixes. The contract itself is in `CLAUDE.md` → *Project Output Folder Layout*. |
| [`ISO19650_DOC_FOLDER_REVIEW.md`](ISO19650_DOC_FOLDER_REVIEW.md) | ⛔ Superseded (Jul 2026). Historical: about half its findings are fixed. |
| [`AGENT_FIX_PROMPT_ISO19650_CONSOLIDATION.md`](AGENT_FIX_PROMPT_ISO19650_CONSOLIDATION.md) | ⛔ Superseded. Work prompt for the consolidation, now landed. |
| [`ISO19650_INREVIT_VERIFICATION.md`](ISO19650_INREVIT_VERIFICATION.md) | In-Revit verification checklist for the consolidation. |
| [`CONSOLIDATION_PROGRESS.md`](CONSOLIDATION_PROGRESS.md) · [`BRANCH_CONSOLIDATION_LOG.md`](BRANCH_CONSOLIDATION_LOG.md) | Historical progress logs. |

## Deployment & operations

`DEPLOYMENT.md` · `DEPLOY_RUNBOOK.md` (✅ authoritative for Render sizing/connection budget) ·
`SERVER_GO_LIVE.md` · `CI_GREEN_BASELINE.md` · `EF_SCHEMA_WORKFLOW.md` · `PUSH_FIREBASE.md` ·
`EMAIL_RESEND.md` · `PHOTO_WORKFLOW_DEPLOY.md` · `PLANSCAPE_DEPLOYMENT_REACHABILITY.md` ·
`PLANSCAPE_CONNECT_TROUBLESHOOTING.md` · `PLANSCAPE_IDENTITY_HANDOFF.md` · `PLANSCAPE_PROTOCOL.md` ·
`PLANSCAPE_ALIGNMENT_AUDIT.md` · `PRE_MERGE_CHECKLIST.md`

## User guides (describe shipped behaviour)

`BIM_MANAGEMENT_GUIDE.md` · `DOCUMENT_MANAGER_GUIDE.md` · `TAGGING_WORKFLOW_GUIDE.md` ·
`TAGGING_PROCEDURES_GUIDE.md` · `TAG_CREATION_GUIDE.md` · `TEMPLATE_MANAGER_USER_GUIDE.md` ·
`PLACEMENT_CENTRE_GUIDE.md` · `MATERIAL_HUB_USER_GUIDE.md` · `HEALTHCARE_USER_GUIDE.md` ·
`STING_ELECTRICAL_LAYMANS_GUIDE.md` · `LPS_USER_GUIDE.md` · `BOQ_QS_LAYMANS_GUIDE.md` ·
`DRAWINGS_PRODUCTION_LAYMANS_GUIDE.md` · `PENETRATION_WORKFLOW_GUIDE.md` · `MEP_SYMBOL_GUIDE.md` ·
`WIRE_ANNOTATION_GUIDE.md` · `IDS_AUTHORING_GUIDE.md` · `bcc-guide.md` ·
`UNIVERSAL_TAG_MANUAL_CONFIG_GUIDE.md` · `UNIVERSAL_TAG_BADGE_GLYPH_GUIDE.md`

## Drawings, templates & title blocks

`AEC_FILTER_LIBRARY.md` · `AEC_PRODUCTION_SET_STRATEGY.md` · `STING_MANAGED_TEMPLATES_DESIGN.md` ·
`DRAWINGS_PRODUCTION_REVIEW.md` · `DRAWING_VG_RESEARCH.md` · `MEP_DRAWING_TYPES_PRINT_READY_RUNNER.md` ·
`TITLE_BLOCK_FAMILY_DESIGN.md` · `TITLE_BLOCK_FAMILY_INVENTORY.md` · `TITLE_BLOCK_GENERATOR_RESEARCH.md` ·
`ISO_ANNOTATION_SYMBOLS_PLAN.md` · `ISO_ANNOTATION_SYMBOLS_REVIEW.md` · `US_STANDARDS_PRESET.md` ·
[`QR1_REVIT_TEST_SCRIPT.md`](QR1_REVIT_TEST_SCRIPT.md) ✅ — the in-Revit checks for the sheet QR
stamp. Everything else in the QR work is covered by tests; the `ImageType.Create` /
`ImageInstance.Create` path is confirmed only by the compiler, and this closes it.
[`DRAWING_REVIT_TEST_SCRIPT.md`](DRAWING_REVIT_TEST_SCRIPT.md) ✅ — the in-Revit check for drawing
production (DTW-82): what the one-click `DrawingTypes_SelfTest` automates (rolled back), then the
prioritised manual steps — two-user worksharing, undo, Escape, visual checks, renames, de-DE Excel.
[`WORKLOG_DRAWING_TYPES.md`](WORKLOG_DRAWING_TYPES.md) ✅ — the running review-and-fix log for drawing
production: resume point, findings, decisions and the in-Revit checks still to run.
[`DRAWING_CATALOGUE_TEST_PLAN.md`](DRAWING_CATALOGUE_TEST_PLAN.md) ✅ — test plan for the drawing
catalogue (93 types, 36 style packs, 290 filters): §1 lists the automated checks that run on a plain
test host, §2 the in-Revit checks that have never been run.

## BOQ, cost & sustainability

`BOQ_ACCURACY_AUDIT.md` · `BOQ_QS_GAPS_PROMPT.md` · `COST_MANAGEMENT_IMPLEMENTATION_PLAN.md` ·
`VIEWER_COST_DATAFLOW.md` · `SUSTAINABILITY_WORKFLOW_HARDENING_PROMPT.md` ·
`BOQ_5D_*.md` / `BOQ_COST_MANAGER_5D_WORKSPACE_PROMPT.md` / `BOQ_INLINE_ACTIONS_SLICE3_PROMPT.md` /
`BOQ_REVIEW_AND_HARDENING_PROMPT.md` (work prompts — intent, check against `CHANGELOG.md`)

Also `BOQ_COST_INTEGRATION_AND_FIXES_PROMPT.md` · `BOQ_QS_IMPLEMENTATION_PROMPT_P1-P4.md` ·
`PROJECT_MANAGEMENT_COST_CONTROL_PROMPT.md` (work prompts) and
[`guides/SUSTAINABILITY_CARBON_COSTING_LAYMANS_GUIDE.md`](guides/SUSTAINABILITY_CARBON_COSTING_LAYMANS_GUIDE.md),
a plain-English guide to the carbon and costing workflow. **Note:** `BOQ_5D_PHASE2_PROMPT.md` and
`BOQ_5D_P2_PROMPT.md` are different documents with confusingly similar names — the first covers the
five enhanced-rebuild items, the second the 4D tab, inline forms and link multiplier.

## Placement, symbols & families

`PLACEMENT_CENTRE_REVIEW.md` · `PLACEMENT_FAMILY_AUTHORING.md` · `PLACEMENT_SEED_VARIANT_COVERAGE.md` ·
`PLACEMENT_SEEDS_SWAP_AND_ALGORITHM_DESIGN.md` · `PLACEMENT_REAL_GEOMETRY_AND_HOST_FIRST_ADVISORY.md` ·
`SYMBOL_GAP_AUDIT.md` · `SYMBOL_LIBRARY_REUSE_SCOPE.md` · `SYMBOL_CACHE_TEST_PLAN.md` ·
`SLD_SYMBOL_WORKFLOW_AND_GAPS.md` · plus `PLACEMENT_*_PROMPT.md` work prompts

## Interop & multi-host

`MULTI_HOST_INTEGRATION_PLAN.md` · `CROSS_HOST_ROUND_TRIP_RUNBOOK.md` ·
`CROSS_HOST_VALIDATION_CHECKLIST.md` · `PHASE_186_BONSAI_INTEGRATION.md` ·
`PHASE_186_VERIFICATION_CHECKLIST.md` · `MVP_SCOPE_BONSAI.md` · `EXPORTER_TEXTURES.md` ·
`MCP_V2_CAPABILITY_EXPOSURE.md` · `MCP_V2_AGENT_BRIEF.md` (work prompt)

## Parameters & tagging internals

`PARAMETER_DUPLICATES.md` · `PARAM_BINDING_DOMAIN_MAP.md` · `CATEGORY_BINDING_COVERAGE_REPORT.md` ·
`TAGGING_WORKFLOW_ANALYSIS.md` · `UNIVERSAL_TAG_*.md` (build sheets and runners) ·
`tagstudio-family-stage-tests.md`

*(`TOKEN_DEPTH_LIVE_ENHANCEMENTS_RUNNER.md` retired — E1–E5 all shipped; see the
Token-Depth Live entry in [`CHANGELOG.md`](CHANGELOG.md).)*

## Audits, findings & triage

`UNREACHABLE_COMMANDS_TRIAGE.md` · `GAP_ANALYSIS_FINDINGS.md` · `COORDINATION_AUDIT_FINDINGS.md` ·
`MEETINGS_AUDIT.md` · `VISUALIZE_AUDIT.md` · `PHASE_Z_AUDITS.md` · `PHASE_Z_NUMERIC_FOLLOWUPS.md` ·
`LIVEKIT_AND_CORPORATE_UI_FINDINGS.md` · `PHASE6_CLIENTLESS_CONTROLLER_TRIAGE.md` · `VERIFIED.md`

## Redesign plans (intent — verify against the code before trusting)

`BIM_REDESIGN_PLAN.md` · `DOCS_REDESIGN_PLAN.md` · `CREATE_TAGS_REDESIGN_PLAN.md` ·
`INTEROP_REDESIGN_PLAN.md` · `MODEL_REDESIGN_PLAN.md` · `SETUP_REDESIGN_PLAN.md` ·
`TAGGING_REDESIGN_PLAN.md` · `TAGSTUDIO_REDESIGN_PLAN.md` · `UI_CLEANUP_CAMPAIGN.md` ·
`UI_PHASE_B_PATTERNS.md` · `ACC_UI_SHELL_GRID_CONTRACT.md` · `PLATFORM_ENHANCEMENT_PROPOSAL.md` ·
`DESIGN_MODELING_AUTOMATION_ROADMAP.md` · `RESEARCH_GANTT_AND_CLASH.md` · `MOBILE_DEFERRED_FEATURES.md`

## Smoke tests & QA

| Doc | Status |
|---|---|
| [`examples/_smoke_test_schema.md`](examples/_smoke_test_schema.md) | ✅ **Current.** The contract for a generated, CI-gated smoke-test checklist: what a step may declare, what `tools/check_smoke_test.py` proves, and — stated plainly — what it cannot (anything about real Revit geometry). Owner-agnostic; read this before adding an owner pack. |
| [`examples/KUT/README.md`](examples/KUT/README.md) | ✅ **Current.** What lives in the KUT example folder. The *deployable* overlay pack is `project-templates/KUT/_BIM_COORD/`, not here. |
| [`examples/KUT/REVIT_SMOKE_TEST.md`](examples/KUT/REVIT_SMOKE_TEST.md) | ✅ **Current — GENERATED, do not edit.** Rendered from `examples/KUT/smoke_test.json` by `tools/build_smoke_test.py`. Hand edits are reverted by the gate. |
| [`examples/SYMBOL_SLD/REVIT_SMOKE_TEST.md`](examples/SYMBOL_SLD/REVIT_SMOKE_TEST.md) | ✅ **Current — GENERATED, do not edit.** Rendered from `examples/SYMBOL_SLD/smoke_test.json`. The Revit checklist for the symbol library and SLD work ported from PR #951: preflight, Create All, line weights, orientation audit, standard switch, SLD generation, the Symbols and SLD workflow, DWG to model. Not yet walked in Revit. |

The hand-maintained checklists below predate that pipeline. They are still the
only coverage for their areas, but none is gated — treat each as a point-in-time
artefact and check its date before trusting a step:

`SMOKE_TEST_ConduitSleeve.md` · `SMOKE_TEST_PM_COMPLETE.md` · `ELECTRICAL_SMOKETEST_CHECKLIST.md` · `MEP_SMOKETEST_CHECKLIST.md` ·
`UNIVERSAL_TAG_DUCT_SMOKE_TEST.md` · `PR306_MANUAL_QA.md` · `GOLD_CONSOLIDATED_SWEEP_CHECKLIST.md`

## KUT mobilisation pack (issued documents + their generators)

The pack the Kampala Uganda Temple project is being run from. Mobilisation began the week of
25 August 2026 and these documents are relied on now.

**Two rules govern every file in this section.** The generated documents never name the
tooling — no product name, command, parameter or file path — because they are read by the client
and by every consultant, and the Appointing Party is entitled to require a check without being
told the instrument. And no generated file is ever hand-edited: edit the generator and
regenerate. Both rules are enforced by `tools/check_kut_documents.py`, so breaking either fails
CI rather than reaching an issue.

| Document | Status |
|---|---|
| [`../KUT_DOCS_WORKING/issued/KUT_BIM_Execution_Plan.docx`](../KUT_DOCS_WORKING/issued/KUT_BIM_Execution_Plan.docx) | ✅ **Current — DRAFT P01 (S0), not yet issued. GENERATED, do not edit.** `KUT-SMB-ZZ-ZZ-RP-Z-0001`. What the project requires. Built by `tools/build_bep.py`. |
| [`../KUT_DOCS_WORKING/issued/KUT_Project_Delivery_Playbook.docx`](../KUT_DOCS_WORKING/issued/KUT_Project_Delivery_Playbook.docx) | ✅ **Current — DRAFT P01 (S0), not yet issued. GENERATED, do not edit.** `KUT-SMB-ZZ-ZZ-RP-Z-0002`. How a task team satisfies the BEP; the document a consultant works from. Built by `tools/build_team_playbook.py`. |
| [`../KUT_DOCS_WORKING/issued/KUT_Document_Control_Standard.docx`](../KUT_DOCS_WORKING/issued/KUT_Document_Control_Standard.docx) | ✅ **Current — DRAFT P01 (S0), not yet issued. GENERATED, do not edit.** `KUT-SMB-ZZ-ZZ-RP-Z-0003`. Numbering, revision, issue and retirement. Built by `tools/build_document_control.py`. |
| [`../KUT_DOCS_WORKING/issued/KUT_Mobilisation_Information_Request.docx`](../KUT_DOCS_WORKING/issued/KUT_Mobilisation_Information_Request.docx) | ✅ **Current — DRAFT P01 (S0), not yet sent. GENERATED, do not edit.** `KUT-SMB-ZZ-ZZ-RP-Z-0004`. The items only the Lead Appointed Party and Appointing Party can supply. Built by `tools/build_symbion_request.py`. |
| [`../KUT_DOCS_WORKING/issued/KUT_Master_Information_Delivery_Plan.xlsx`](../KUT_DOCS_WORKING/issued/KUT_Master_Information_Delivery_Plan.xlsx) | ✅ **Current — DRAFT P01 (S0), not yet issued. GENERATED, do not edit.** `KUT-SMB-ZZ-ZZ-SH-Z-0001`. Every deliverable, when it lands, and one delivery-plan sheet per appointed party. Built by `tools/build_midp.py` + `tools/midp_rows.py`. |
| [`../KUT_DOCS_WORKING/issued/KUT_BIM_MANAGER_PLAYBOOK_INTERNAL_STINGTOOLS.docx`](../KUT_DOCS_WORKING/issued/KUT_BIM_MANAGER_PLAYBOOK_INTERNAL_STINGTOOLS.docx) | ✅ **Current — INTERNAL, hand-maintained.** The only document in the pack that may name the tooling, and the only one not generated. Never issued to the client or to a consultant. |
| [`../project-templates/KUT/_BIM_COORD/lod_matrix.json`](../project-templates/KUT/_BIM_COORD/lod_matrix.json) | ✅ **Current — GENERATED, do not edit.** The tiered LOD overlay the close-out gate runs against. Built by `tools/build_kut_lod_overlay.py`; `--check` proves it still matches the corporate baseline. |

| Generator / tool | What it does |
|---|---|
| `tools/build_bep.py` · `tools/build_team_playbook.py` · `tools/build_document_control.py` · `tools/build_midp.py` · `tools/build_symbion_request.py` | The five generated documents. Change content HERE, never in the `.docx` / `.xlsx`. |
| `tools/build_kut_lod_overlay.py` | The LOD overlay, and the tier definitions (A serialised plant · B maintainable devices · C warranted fabric · FF&E · D everything else). `--check` is CI-gated. |
| `tools/build_smoke_test.py` | The manual Revit smoke-test checklist, rendered from `examples/KUT/smoke_test.json`. |
| `tools/corporate_docx.py` | ✅ **The shared house style.** One definition of page setup, palette, headings, tables and callouts, so the issued set looks like one set. A change here changes every document at its next build. Also owns the deterministic, stamped save. |
| `tools/kut_docs_lib.py` | Determinism and the two staleness digests (`inputs-sha256` over the generators, `parts-sha256` over the document's own parts), plus stdlib readers for `.docx` / `.xlsx`. Stdlib-only so the gate runs on a bare runner. |
| `tools/midp_schema.py` | The MIDP/TIDP columns, permitted-value lists and drop-down column mapping. Shared by the builder and the merge tool so a return is validated against exactly what the workbook offered. |
| `tools/check_kut_documents.py` | ✅ **The gate.** Proves the pack is internally consistent, matches the LOD overlay, names no tooling, and is a current un-edited regeneration. Run by `.github/workflows/kut-document-gate.yml`. It proves nothing about whether the requirements are *right*, and nothing about a real Revit model. |
| `tools/merge_tidp.py` | Merges returned TIDP workbooks into the register. **Preview by default**; writes only on `--apply`; refuses a conflicting `Ref` unless told otherwise. |

## Audits, proposals and role model

Dated reports and proposals. Each states the commit it was measured on; read the date before acting
on a row, and check `CHANGELOG.md` for what has since landed.

[`DOCUMENT_LIFECYCLE_ALIGNMENT_AUDIT.md`](DOCUMENT_LIFECYCLE_ALIGNMENT_AUDIT.md) (measured
2026-08-01; row L2 is marked closed in the document itself) ·
[`ROLE_MODEL_MIGRATION_PROPOSAL.md`](ROLE_MODEL_MIGRATION_PROPOSAL.md), with the reconciliation
query at `Planscape.Server/tools/role-reconciliation-sheet.sql` ·
[`KUT_INTEGRATION_READINESS_2026-09.md`](KUT_INTEGRATION_READINESS_2026-09.md) (measured
2026-09-10 @ `d318dcbee`) — per-integration verdicts for Fohlio / Niagara / ACC against what the
issued KUT documents promise: ACC and Niagara **wired but unproven**, Fohlio's contracted CSV tier
**works**. Names the one credential and the five offline fixes that stand between the pack and a
proven coordination cycle ·
[`PROMPT_KUT_INTEGRATION_BUILD.md`](PROMPT_KUT_INTEGRATION_BUILD.md) (work prompt, written
2026-09-10) — the build that closes what the readiness report found, ordered by what unblocks KUT
soonest. Eight offline tasks, each with the command that proves it and the sabotage that must break
it; three third-party-blocked items are quarantined in their own section ·
[`PROMPT_KUT_INTEGRATION_BUILD_2.md`](PROMPT_KUT_INTEGRATION_BUILD_2.md) (work prompt, written
2026-09-10) — the second build pass, after PR #927. Finishes the defect class #927 half-closed:
a failed ACC issue read still reads as "the issues are gone", and a malformed Niagara feed still
reads as "live, nothing commissioned" while overwriting the cached fallback. Seven offline tasks ·
[`KUT_LIVE_VERIFICATION_RUNBOOK.md`](KUT_LIVE_VERIFICATION_RUNBOOK.md) (written 2026-09-10) — how to
prove ACC, Niagara and Fohlio against the real tenant / station / designer, for the three items no
developer can close alone. Per item: who must act first, what they must supply, the steps, the
**observable** proof, and what the failure actually looks like. The ACC section is overdue —
mobilisation began the week of 25 August 2026 ·
✅ [`KUT_DEEP_REVIEW_2026-10.md`](KUT_DEEP_REVIEW_2026-10.md) (started 2026-10-04) — the repeated
nine-angle review of the KUT work: method, per-loop finding tables, every fix with its red/green
test, rejected findings, and the deferred items logged as KUTDR-* in the ROADMAP ·
[`PROMPT_ACC_UNATTENDED_OPERATION.md`](PROMPT_ACC_UNATTENDED_OPERATION.md) (work prompt,
written 2026-09-10) — the third KUT/ACC pass, about operation rather than
correctness: the fortnightly coordination cycle cannot run without a human clicking four
dialogs, though the ACC clients are already Revit-free and three automation substrates are
already wired. Six offline tasks, and an explicit list of what must stay manual ·
[`PHASE6B_CAPABILITY_VERIFICATION.md`](PHASE6B_CAPABILITY_VERIFICATION.md) ·
[`MEP_PRINT_READY_PUNCHLIST_RUNNER.md`](MEP_PRINT_READY_PUNCHLIST_RUNNER.md) (work prompt)

## Domain packs

`HEALTHCARE_PACK_DESIGN.md` · the seven healthcare work prompts — intent at the date each was written, check against `CHANGELOG.md` before assuming any of it shipped: `HEALTHCARE_ACCURACY_FIXES_PROMPT.md` · `HEALTHCARE_CHANGELOG_ROADMAP_FIX_PROMPT.md` · `HEALTHCARE_COMPLETENESS_FIXES_PROMPT.md` · `HEALTHCARE_DEFERRED_IMPLEMENTATION_PROMPT.md` · `HEALTHCARE_GAP_FIXES_PROMPT.md` · `HEALTHCARE_PHASE199_FIXES_PROMPT.md` · `HEALTHCARE_PROFILE_COVERAGE_PROMPT.md` · `PROMPT_KUT_PHASE_192_IMPLEMENTATION.md` (⛔ historical — the `WORKFLOW_GateAudit.json` it specifies has been deleted; `WORKFLOW_KUT_GateAudit.json` is the gate-audit chain) · `PROMPT_KUT_SMOKE_TEST_RECONCILIATION.md`
`HEALTHCARE_PACK_DESIGN.md` · `PROMPT_KUT_PHASE_192_IMPLEMENTATION.md`

✅ `ELECTRICAL_STANDARDS_SOURCES.md` — where the BS 7671 Appendix 4 tables and the IEEE 1584-2018
coefficients came from, and which rows are two-source checked

## Tagging — current

- [Universal tag conformance](UNIVERSAL_TAG_CONFORMANCE.md) ✅ — the four code contracts the universal tag does not yet meet
- [Universal tag load-conflict sources](UNIVERSAL_TAG_LOAD_CONFLICT_SOURCES.md) ✅ — every source that can type a shared parameter wrongly, audited; why a blank project still conflicts
- [Universal tag family-parameter hygiene](UNIVERSAL_TAG_FAMILY_PARAM_HYGIENE.md) ✅ — which parameters belong in a tag family, and why three tier gates could never be driven
- [Universal tag propagation test](UNIVERSAL_TAG_PROPAGATION_TEST.md) ✅ — the current executable test: what is already proven, the run, the log lines, V1-V8, triage
- [Tag label: ten tier BOOLs to one depth INTEGER](UNIVERSAL_TAG_LABEL_INTEGER_MIGRATION.md) ✅ — the 70 formulas to paste, generated from the build sheet; why the gate must be bound to the tagged element
- [Tag label migration — flat paste-list](UNIVERSAL_TAG_LABEL_INTEGER_MIGRATION_PASTE.txt) ✅ — the same 70 formulas as plain text, one row after another, for pasting into Edit Label
- [Propagate + recategorise, in order](UNIVERSAL_TAG_PROPAGATE_AND_RECATEGORISE.md) ✅ — the two library-wide jobs, the three collisions between them, and the sequence that survives a deploy
- [Universal tag Duct smoke test](UNIVERSAL_TAG_DUCT_SMOKE_TEST.md) ⛔ SUPERSEDED
- [F-9 spatial code reconciliation](F9_SPATIAL_CODE_RECONCILIATION.md) ✅ — five level + three LOC vocabularies, measured
- [G-8 Type vs Instance binding](G8_TYPE_VS_INSTANCE_BINDING.md) ✅ — proposal; option D applied 2026-09-28 (PARAM-11)
- [Tagging workflow analysis](TAGGING_WORKFLOW_ANALYSIS.md) ⛔ SUPERSEDED
- [Universal tag badge/glyph guide](UNIVERSAL_TAG_BADGE_GLYPH_GUIDE.md) ⛔ SUPERSEDED


- ✅ [`LPS_TAG_MASTER_BUILD_SHEET.md`](LPS_TAG_MASTER_BUILD_SHEET.md) — the 88-row
  hand-authoring spec for `STING_LPS_Tag_Universal`, the Multi-Category master the
  nine LPS tags take their label from. GENERATED by
  `tools/gen_lps_authoring_sheet.py`; regenerate rather than edit.

- ✅ [`LPS_MASTER_CORRECTIONS.md`](LPS_MASTER_CORRECTIONS.md) — the twelve rows that
  changed when numeric parameters were repointed at their TEXT twins, for a master
  already part-built. Generated by `tools/gen_delta.py`.

- ✅ [`SPECIALIST_TAG_BUILD_SHEET.md`](SPECIALIST_TAG_BUILD_SHEET.md) — hand-authoring
  spec for the four bespoke drawing tags (Fire Door, Accessible Door, Room Finish,
  Fire Compartment): label rows, formulas, types, and the post-build steps that wire
  them into the fire-strategy, floor-finishes and accessibility drawing types.

## Unclassified — indexed, not yet triaged



**These are listed so they are not invisible, not because anyone has read them.**

Every other section marks a document ✅ current or ⛔ superseded. Nobody has made

that call for the files below, and guessing would be worse than saying so: a wrong

✅ sends a reader to act on a stale plan.



They were named nowhere in this index until 2026-09-09, which meant a reader

checking whether a document existed concluded it did not. `tools/check_docs_index.py`

now fails when a `docs/*.md` is named nowhere here, so the list cannot grow silently.



**This section should only shrink.** Moving a file out of it — into the section it

belongs to, with a ✅ or ⛔ — is the work; it needs someone who knows whether the

document still describes the code.



- `BINDING_PROFILES.md`

- `BOQ_5D_ENHANCED_REBUILD_PROMPT.md`

- `BOQ_5D_ENHANCEMENTS_PROMPT.md`

- `BOQ_LOOKUP_FORMULA_AUDIT.md`

- `CLIENT_SERVER_VOCABULARY_PROPOSALS.md`

- `CREATEPARM_BINDING_DRAFT.md`

- `DOCUMENT_MANAGER_GAPS_RUNNER.md`

- `HEALTHCARE_TAG_CATEGORY_PROPOSAL.md`

- `HVAC_GAP_ANALYSIS.md`

- `HVAC_GAP_REMEDIATION_PROMPT.md`

- `KIBALE_REVIT_VERIFICATION.md`

- `KNP26_READINESS.md`

- `MATERIAL_SCHEDULE_BASELINE_LAYER2_LAYER3_SPEC.md`

- `MATERIAL_SCHEDULE_GAPS_RUNNER_PROMPT.md`

- `MATERIAL_SCHEDULE_T6_FAMILY_MATERIALS_PROPOSAL.md`

- `NATIVE_TYPE_MIGRATION_ANALYSIS.md`

- `OPERATOR_SESSION_KIBALE.md`

- `PERFECT_PLACEMENT_PROMPT.md`

- `PLACEMENT_CENTRE_REVIEW_AND_FIX_PROMPT.md`

- `PLACEMENT_LIBRARY_TAB_AND_DWG_BRIDGE_PROMPT.md`

- `PLACEMENT_SEEDS_SWAP_IMPLEMENTATION_PROMPT.md`

- `PROMPT_BRANCH_AND_WORKSPACE_TRIAGE.md`

- `PROMPT_KUT_LIFECYCLE_INTEGRATION.md`

- `PROMPT_KUT_MOBILISATION_HARDENING.md`

- `RESEARCH_PROMPT_livekit_and_corporate_ui.md`

- `ROUND_TRIP_R1_R2_SPEC.md`

- `TAG_FAMILY_LIBRARY_STRATEGY.md`

- `TAG_TEST_PROTOCOL.md`

- `UNIVERSAL_TAG_CONFLICT_RESOLUTION_RUNBOOK.md`

- `UNIVERSAL_TAG_DUCT_SMOKE_TEST_RUN.md`

- `UNIVERSAL_TAG_FIELDLIST_ADD_ORDER.md`

- `UNIVERSAL_TAG_FINALIZE_RUNNER.md`

- `UNIVERSAL_TAG_INTEGRATION_RUNNER.md`

- `UNIVERSAL_TAG_LABEL_BUILD_SHEET.md`

- `UNIVERSAL_TAG_MASTER_EDIT_DELTA.md`

- `UNIVERSAL_TAG_TASK4_STEP2_PATCH.md`

- `UNIVERSAL_TAG_TEARDOWN_RUNNER.md`

- `VERIFY_PHASE1.md`

- `VISIBILITY_CENTER_ENHANCEMENTS_RUNNER.md`

- `VISIBILITY_CENTER_RUNNER.md`

- `WIRE_ELEMENT_ANNOTATION_SCOPE.md`

- `archicad-zone-mapping-guide.md`
