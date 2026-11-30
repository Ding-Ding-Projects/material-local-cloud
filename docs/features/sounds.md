# Action sounds

`Features/Sounds`: one playback path (`ActionSounds`). A cue plays only when the `sounds` switch is on, its own cue switch
is on, the volume is above 0, low stimulation (reduced motion) does not forbid it and it is not quiet hours. Below 100 percent
the Windows sound file is scaled by `WavScaler`; if it cannot be scaled the cue stays silent rather than loud. Playback runs on
a worker thread and any failure is swallowed. Notices of kind success, error and warning play a cue. Checks and captures set
`ActionSounds.Silent`, so nothing is ever played there.
