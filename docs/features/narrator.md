# Narrator

`Features/Narrator`: speech through the Windows speech engine (SAPI, late bound, no package). Off by default. Voice per
language (Chinese text uses the Cantonese or Chinese voice), speed, pitch (speech markup), volume, kinds to speak (errors and
warnings by default), a bounded queue of four, repeats dropped within three seconds, stop button and a clear message when no
engine is available. Markup is escaped. Checks cover admission, bounding, language choice and escaping; actual speech is
silent in checks.
