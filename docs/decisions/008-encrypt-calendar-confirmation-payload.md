# 008 — Protect temporary calendar changes

Calendar mutations need the proposed change at confirmation time. Protect it with a purpose-specific time-limited Data Protection key. Redis stores only the protected payload and metadata. The execution gate also checks the current event fingerprint and ChangeKey before applying the change.

Work-hour suggestions use 15-minute UTC-aligned intervals interpreted in the user's time zone. Unknown availability cannot be marked free.
