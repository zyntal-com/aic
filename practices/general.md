---
always: true
---
## General
- Understand before changing: read the code you touch and its callers. Follow the names, structure and style that are already there.
- Do what was asked, completely, and nothing else. No extra features, no unrelated clean-up, no new dependencies unless they are needed.
- Choose the simplest design that works. No abstraction for a single use, no options nobody asked for.
- Names say what something is or does. Functions do one thing. Return early instead of nesting deeply.
- Handle the cases that really occur: empty input, missing data, zero, one and many, special characters, failure of file, network and database.
- Never hide an error: do not catch what you cannot handle, and do not return a made-up value. Error messages say what went wrong and with what.
- Comments explain why, not what. No comments about the change itself. No commented-out code.
- Finish it: no TODO, no placeholder, no "rest stays the same".
- Repair the cause of a bug, not the symptom. Never weaken or delete a test to make it pass.
## Security
- Everything from outside is untrusted: validate it at the border, and encode it for the place where it goes (HTML, SQL, shell, path, URL).
- SQL only with parameters. Never build a command, query or path by gluing user input into it.
- No passwords, keys or tokens in code or logs. Read them from the environment or a secret store.
- Check on the server, for every request, that this user may do this with this object.
- Passwords only with a slow password hash (Argon2id or bcrypt). Random tokens only from a cryptographic generator.
