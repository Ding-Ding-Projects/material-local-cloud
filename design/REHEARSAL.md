# Rehearsal: Material Local Cloud boards

Gold: none copied. The skill's gold examples are marketing scenes in React; these are working application screens. The craft, framing and review rules that fit were applied, and the rest are listed as not applicable in `HANDOFF.md`.

Beats: not a looping demo. Each stage Tweak is a beat; defaults are the posters.

Boards: 32. Every button on every board was pressed by script in two rounds with no runtime exception. Captured: every board in light and dark at its default stage, and every other stage in light, as `frames/<Board>-<theme>[-<stage>].png`. Headless Microsoft Edge through playwright-core, board size viewport, 1.7 s after load, fonts loaded. The visible desktop was not used.

Automatic audit, run on each render and in a wider pass over both themes, every stage, all four accents, comfortable density and motion off: text contrast of at least 4.5 to 1 against the resolved background, text cut by a clipping box, text past the board edge, text past its own box, overlapping text, text under 10.5 px, controls with no name, runtime warnings. Last wide pass: 466 renders, no finding in those classes. Lists that scroll and deliberate ellipsis are reported separately and were read by eye. The audit does not measure text painted over a sibling fill or a vector graphic; those were checked in frames.

Review by eye, findings and fixes:

1. Main: dock tabs overlapped and the new tab label wrapped. Tabs no longer shrink.
2. Main: log text showed through the drop targets. The overlay is now near solid.
3. Main, S3, DynamoDb, Iam, KeysAndSecrets: empty bands under short lists. Filled with real sections (events, access, changes, rotation notes, usage, activity).
4. Home: engine figures wrapped and the rings crossed the Stop button; later the Stop button touched a cloud node. Figures no longer wrap, the node moved, the button is clear.
5. Home: the last chart segment was missing because a drawn dash does not survive a non-scaling stroke. Replaced with a wipe.
6. Home: service health and the activity list were cut in the middle of a row. Service health is two columns of six whole rows and activity is five whole rows.
7. Queues: the dead letter wire ran behind two nodes. The dead letter queue moved beside the failing function and the wire has its own path.
8. Deploy: one wire passed behind a resource. The graph was laid out again.
9. Topology: dimmed resources were too faint to read and the failing dead letter queue was dimmed. Dimming is now a quiet surface and the failing path always stays lit.
10. LambdaStudio: line number on a highlighted line was under 4.5 to 1. It uses the secondary text colour there.
11. S3: a board class changed the status bar. Renamed.
12. Site: a wire crossed two labels and a line break in the code sample was lost. Both fixed.
13. SuperConfirm: the key covered its label, the slider text sat under the thumb, and the origin button was hidden. The key rests higher, the text is above the slider, and Delete bucket stays visible beside the dialog.
14. Ec2Launch: waiting steps lost their first column. A marker holds it.
15. AppearanceEditor: a board class changed the window frame. Renamed.
16. MotionEditor: the curve pushed settings out of view. The curve is smaller and its handles stay in view.
17. RegexBuilder: the pointer floated away from its button. It now touches the regex button.
18. Notifications: messages covered list actions. They sit over the side panel, clear of its text.
19. Tour: the overlay was outside the window root and lost its styles. Moved inside.
20. Updates: waiting stages repeated their state; the failure output had an empty half. Fixed, with a broken pipeline graphic.
21. Direction change to a console feeling: every board was moved to the new frame, theme and header pattern and rendered again.

Not checked: the hosted canvas, a real screen reader, a full keyboard walk, 125 to 200 percent display scale, other browsers, and intermediate animation frames beyond the 1.7 s frame.
