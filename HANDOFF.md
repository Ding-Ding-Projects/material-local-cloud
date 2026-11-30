# Handoff

## On main (2026-11-30, afternoon)
- Engine: IAM, STS, S3, SQS, DynamoDB, KMS, CloudWatch Logs.
- Desktop: console shell, two-key confirmation, feature seam, close and crash guard, 34 product tools.
- Checks: 564 engine tests pass, 2 skipped; desktop and feature checks pass; 17 guard process tests pass.
- Known defects in the merged app: 186 layout findings (unstyled drop-down lists, swatch contrast), the guard file is
  not copied beside a plain build, duplicate menu entry, plain feature pages, Home not yet to its design.
- A data folder written before the S3 encryption change is not compatible.

## On branches
desktop (fixes in progress), pages (service pages), features-b, delivery (installer built, held), messaging (SNS empty),
security (Secrets Manager and Parameter Store not written), observe (metrics and EventBridge not written), lambda and
cloudformation (do not compile), ec2 (model), machines (drivers, no real machine proof).

## Next
Fix the merged-app defects, merge the remaining pages and features, then the installer and first release.

## Desktop lane, evening of 2026-11-30 (branch ai/feature/20261130-desktop)
- Probe: `--pages`, `--langs`, `--themes`, `--sizes`, `--stages` filters; `--probe-seed` runs a real engine on its own port and folder and fills it with
  buckets and objects, queues and messages, tables and items, keys, users and log groups; `--no-motion` draws settled pages.
- New probe detectors (each watched go red first unless noted): leftover entrance scale and offset (red, then fixed), cut input by text-view extent (red, then fixed),
  floating control over content, left navigation length, icon missing from the symbol font, stray dash, blank input. The last four were added after the fix and not watched red.
- Fixed: entrance motion left cards smaller and shifted for good; accessibility button moved into the status bar; Home rows fill; S3 in health and favourites;
  guard-not-started text in check runs; bilingual close prompt buttons wrap; Ollama second cancel button; 19 icons that the symbol font lacks; converter hints through the language table;
  Locks folder path, Colour format labels and Appearance token names kept literal; motion editor and settings number boxes wide enough.
- Left navigation: a service shows its own entries, any other page shows only its group; every tool is on the new Tools page and in the Services menu groups.
- Guard: close prompt and recovery panels are drawn in every language and theme by the probe stage `guard`; `scripts/session-restore-check.bat` kills a real process and restarts it on the same profile (passes: tabs, active tab, draft).
- Inventory reconciled with the catalogue: 118 rows, no duplicate ids. Built here: filter fold, front provenance and free statement checks (probe stage `statements`).
- Not done: board-by-board polish of every page against design/canvas; the stray dash under page help did not reproduce in any capture; menu-shortcuts, overlay-panels, rich-controls, settings-explanations, settings-quick-add, rendered-provider-text, download-handoff stay unbuilt; display scales 125 to 200 percent are not probed.
