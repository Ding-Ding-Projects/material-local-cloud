# Attention modes

Five independent modes, each off by default: Focus, Low stimulation, Time awareness, One thing at a time and Momentum.
`Features/Adhd` holds the decision (`AdhdModes.Resolve`) and the overlay (`AdhdFeature`); `Pages/Adhd` holds the switches.

- Focus dims everything except the workspace with bands that never take input, and an exit button stays at the top.
- Low stimulation sets reduced motion on top of the Windows setting, silences sounds and limits toasts to warnings and errors.
- Time awareness shows the 24-hour time, how long the window has been open and how long since any input or change.
- One thing at a time keeps one user-chosen next action visible across restarts until marked done.
- Momentum shows a quiet prompt after a chosen number of minutes without input; "not now" holds for one hour or until tomorrow.
- Copy states facts only: no streaks, scores or congratulation, and the modes are not presented as medical.
- School mode keeps all five available and never changes them.
- Checks: 16 rules checks. Gap: the dimming bands find the workspace from the shell layout; if the shell layout changes the
  bands are skipped and only the exit chip is missing too (nothing is hidden).
