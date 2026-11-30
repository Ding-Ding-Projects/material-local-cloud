# Material Local Cloud design handoff

Design only. Nothing on these boards is implemented, verified or shipped by this document. All figures are sample data and every board says so.

The product is a Windows 11 desktop application over a local engine that answers the AWS API at http://127.0.0.1:4566. The independent project notice appears in the status bar of every desktop board.

## Direction

A console feeling: slim dark global bar with a Services menu, wide search (Alt+S), terminal, notifications, settings, region and account; a favourites bar; per-service left navigation that collapses; breadcrumbs; page header with a count, an Info link, refresh, Actions and one primary button; dense tables with checkboxes, sorting, filter, paging and preferences; a bottom or side split panel; detail pages with a summary and tabs; stepped create wizards with an information panel and a review; message bars at the top. Dock tabs and split panes stay.

Own mark, own icons, own words. No Amazon or AWS logos, service icons, fonts, orange #FF9900 or navy #232F3E. The primary accent is a warm pink-red, links are blue. Light is the default theme, dark is complete.

## Files

- `project/canvas.json`: pages, boards, sticky notes.
- `project/*.dc.html`: one self-contained board each. Network use is one Google Fonts stylesheet (JetBrains Mono, Roboto Flex). In the application the fonts are bundled.
- `frames/*.png`: rendered review frames, `<Board>-<theme>[-<stage>].png`.

The shared stylesheet, window frame, breadcrumb, Actions menu, pager and helper code are the same text in every board between marker comments (`@theme`, `@top`, `@tabs`, `@crumb`, `@actions`, `@pager`, `@end`, `@base`, `@super`, `@superjs`, `@dialog`). Board markup was written by hand; the shared blocks were copied between the markers mechanically. Change a shared block in all boards together.

## Tweaks

Every board: `accent` (colour, default `#D4246F`; also `#B3402A`, `#7A4FD0`, `#0E7C66`), `dark` (default off), `motion` (default on; off stills everything, as does the system reduced motion setting).

| Page | Board | More Tweaks | Sticky note covers |
| --- | --- | --- | --- |
| Shell | Main | density; stage: workspace, dragging, dropped, services menu, region menu | Shell, docked panes, split panel |
| Shell | ShellMin (960 x 720) | density | Smallest size, nothing removed |
| Shell | Palette | stage: commands, catalog | Finder and New tab catalog |
| Home | Home | density; stage: running, starting, stopped | Widgets and engine |
| Storage | S3 | density; stage: browsing, uploading, uploaded, create wizard | Detail page, upload, wizard |
| Storage | DynamoDb | density | Query builder, items, stream |
| Messaging | Queues | density; stage: flowing, backlog, redriven | Fan-out and dead letters |
| Compute | LambdaStudio | stage: succeeded, ready, running, failed | Code, test, timeline, logs |
| Compute | Deploy | stage: review, deploying, complete, rollback | Template, graph, change set |
| Security | Iam | stage: allow, explicit deny, implicit deny | Policy editor and simulator |
| Security | KeysAndSecrets | density; stage: secrets, keys, parameters | Keys, secrets, parameters |
| Observe | Requests | density | Request inspector and replay |
| Observe | Topology | stage: live, quiet, failing | Resource map |
| Settings | Settings | stage: english, cantonese, bilingual | Settings and search |
| Settings | Onboarding | stage: language, folder, engine, profile, done | First run |
| Stages | Stages | stage: failure, loading, empty, offline, success | Five required stages |
| Safety | SuperConfirm, SuperConfirmNarrow (390) | stage: one key, untouched, both keys, partial slider, full slider, authorized, failed, cancelled | Two-key confirmation |
| Machines | Ec2Instances | density; stage: running, starting, terminated | Instance table and split panel |
| Machines | Ec2Launch | stage: wizard, review, installing, ready, failed | Launch wizard and build |
| Machines | Ec2Network | stage: allowed, denied, quiet | VPC map and rules |
| Machines | Ec2Storage | density; stage: volumes, snapshots, images | Volumes, snapshots, images |
| Features | AppearanceEditor | stage: element, theme, colour | Per-element editor, colour picker, contrast |
| Features | MotionEditor | stage: expressive, calm, standard, playful | Duration, curve, stagger, profiles, preview |
| Features | RegexBuilder | stage: building, invalid, library | Full builder anchored to a search field |
| Features | Notifications | stage: toasts, centre, quiet | Messages, centre, quiet hours |
| Features | Locks | stage: list, ladder, authenticator, ticket | Locks, unlock ladder, authenticator, tickets |
| Features | Tools | stage: base64, converter, types, docs | Base64, converter, JSON to types, offline docs |
| Features | Tour | stage: step one to step six, skipped, finished | Guided tour over the shell |
| Updates | Updates | stage: coming soon, ready, installing, success, failed | Update progress and takeovers |
| Site | Site (1440 x 1180), SitePhone (360 x 1480) | none | Documentation site |


## Motion

Everywhere: staggered spring entry of panels and rows, menu cascade, Services menu columns arriving one after another, message bar drop, split panel slide, tab underline spring, checkbox and switch spring, chart wipe, progress growth, hover lift, press morph, focus ring transition, navigation collapse.

| Board | Dramatic motion and its cause |
| --- | --- |
| Main | Region switch sweeps the map; the dragged tab is carried to a glowing target; log lines arrive |
| Home | The engine cloud wakes with a shock ring and lights services; it breathes while running and is still when stopped |
| S3 | Parts stream into a filling bucket during an upload; the wizard draws the bucket |
| Queues | Messages travel each wire; the dead letter path runs in alarm colour |
| LambdaStudio | Timeline bars grow; cold start glows as heat |
| Deploy | Nodes light one after another; on failure edges run backwards in alarm colour and the failed node shakes |
| Iam | The gate opens on allow and slams shut on deny; trace steps arrive in order |
| KeysAndSecrets | Rotation spins, key dials turn, the reveal countdown drains |
| Topology | Traffic pulses along paths; the selected resource pulses |
| Onboarding | The cloud arrives, the progress ring fills, particles burst at the end |
| Stages | Success burst; failure alarm with a snapping connection; loading shimmer |
| SuperConfirm | Keys insert, turn and spark; bolts retract; the ring charges; the vault rumbles; result shock wave |
| Ec2Launch | Layers land as each step is proved; a scan line runs over the layer being built |
| Ec2Network | Allowed packets flow; denied packets hit the wall |
| Ec2Storage | Snapshots drop onto the chain; the disk turns while attached |
| AppearanceEditor | The chosen element is ringed and every change springs into place |
| MotionEditor | The preview replays with the edited curve, stagger and distance |
| RegexBuilder | Pattern parts pop in, matches glow, a broken pattern shakes |
| Notifications | Messages spring in and drain their time; the bell rings twice; the moon rises for quiet hours |
| Locks | Shackles open, ladder rungs light, the code ring shows time left |
| Tools | Pieces stream from input to output; the article diagram flows |
| Tour | The spotlight glides between stops and pulses; particles at the end |
| Updates | Stages light along the line; rocket and particles on success; siren and broken line on failure |
| Site, SitePhone | The labelled demonstration moves a file through three steps |

Loops run only while something is live (running engine, traffic, working step, unread pulse). Durations: 160 ms hover, 220 to 320 ms state, 420 to 500 ms entry, 700 to 1100 ms dramatic. Easings: standard `cubic-bezier(.2,0,0,1)`, emphasised `cubic-bezier(.05,.7,.1,1)`, spring `cubic-bezier(.34,1.45,.5,1)`. Stagger 40 ms.

## Tokens for WPF

| Role | Light | Dark |
| --- | --- | --- |
| Global bar, status bar | #16181F | #0A0B0F |
| Page background | #EEF0F4 | #101117 |
| Quiet surface | #F8F9FB | #15171E |
| Surface, container | #FFFFFF | #1A1C25 |
| Surface 2, 3, 4 | #F3F5F8, #E7EAF0, #D5DAE4 | #21242F, #2B2F3C, #3A4051 |
| Outline, strong outline | #D4D9E3, #818A9F | #343A4A, #667087 |
| Text, secondary, tertiary | #14171F, #3D4556, #525B6E | #E8EAF1, #BAC0CF, #A1A9BB |
| Primary (accent), on primary | #D4246F, #FFFFFF | #ED84A3, #17060E |
| Warm graphic accent | #D4246F | #EB7C9D |
| Link, active line | #0B55B7 to #0B5FCC | #7DB8FF, #6FB0FF |
| Selected container, on selected | #E4EFFE, #0A2A5C | #172D4C, #D3E5FF |
| Chart emphasis, context | #0B5FCC, #8FBAF2 | #6FB0FF, #2F62A8 |
| Good, container | #0B6140, #DDF4E8 | #5FD79B, #14352A |
| Warning, container | #6E4B00, #FCEFC9 | #F2C94C, #3A3217 |
| Error, container | #B01B1B, #FDE3E1 | #FF8F86, #451F22 |
| Info, container | #0B55B7, #E1EDFD | #7DB8FF, #15304F |
| Series 1, 2, 3 | #3E4BD0, #14937F, #9C2F66 | #6675E8, #1FA88A, #B8478E |
| Message bars | #0B5A3E, #A61B1B, #0B4FA8, white text | same |

Dark primaries of the other accents: #D68B7A, #A894E6, #78AD9D. The series pass lightness, chroma, colour vision and 3:1 contrast checks against the container surface in both themes.

Type: Roboto Flex. Page title 22/660, container title 16/650, small title 13/620, body 14/400 line 1.43, control 14/620, caption 13, smallest 11.5. Code JetBrains Mono 12.5/20. Numbers are tabular in columns.

Shape: 6 chips, 8 buttons, fields and menu items, 10 to 12 containers and menus, 14 to 16 dialogs. Buttons move to 14 while pressed. Spacing steps of 4 on an 8 rhythm: page gutter 18, container padding 16, control gap 8, widget gap 12. Heights: global bar 44, favourites 34, dock tabs 36, breadcrumbs 30, button 32, small button 27, table header 36, row 34 (42 comfortable), status bar 26, left navigation 216 (44 collapsed). Phone targets 48.

## Stageshow

Skill commit `299140fafd08df55a9c234e610c3f64af3f45531`, freshly installed, not the cache. No example was copied: these are real application screens on a design canvas, not React marketing scenes. References read: SKILL.md, craft.md, framing.md, review.md, and the hand-over part of verify.md.

Applied: one hero and clear hierarchy, words where the eye lands, no voids under lists, one column grid per table, one icon family and weight, even insets, status colours used only for status, text inset of at least 8, no sparkles or purple AI colour, no invented third-party marks, every motion has a cause, films replaced by rendered frames.

Not applicable: 3 to 7 real strings and placeholder bars (these are dense working screens), bleed and crop layouts, satellites, cursor choreography, the phone frame kit, loop gate of `film.mjs`, React kit parts. The icon set is drawn for this product as the brief asks for original line icons.

## Review and fixes

See `REHEARSAL.md`.

## Known limits

- Rendered with a real copy of the board runtime (the generated `support.js` found in another local design folder) and React 18.3.1 in headless Microsoft Edge, not inside the hosted canvas.
- Interactions are sample behaviour in the board. Buttons that only show a message do not have a further board.
- Dragging a tab is a stage, not a drag.
- The notice and the phrase "answers the AWS API" need a wording check before publication.
