# 007 — Consume a confirmation before contacting EWS

Reserve the one execution of each confirmation atomically with a Redis SET NX claim. Keep a receipt briefly after expiration so a late retry can receive the documented error.

Confirm against the complete current draft fingerprint and Exchange ChangeKey, including text beyond the preview. Consume the claim if the result is ambiguous and require a new preview before another action. The stored email action contains the draft ID, fingerprint and authorization metadata. Exchange retains the draft content.
