# 0.2.5 — optional message search

Search message text adds saved local user/Codex messages to the existing title, project and folder search. It starts off. Include archived remains independent. Results include a short message excerpt; hover to read it. Progress, Stop and unavailable/partial-history counts keep the scope visible. Refresh chats repeats the search.

The search uses a single cancellable background worker with bounded JSONL records and no persistent index or AI request. Tools and private reasoning are excluded. Opening a result continues to use the existing Open in Codex handoff; there is no automatic restore, message send or historical-message deep link.
