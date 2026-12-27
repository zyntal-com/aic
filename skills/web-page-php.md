---
description: building a complete PHP page with a form and a database, safely
---
1. One place for the connection (PDO, exceptions on, real prepared statements, utf8mb4), with the settings from the environment.
2. At the top of the page: session, permission check, then handle POST: check the CSRF token, validate every field and collect the errors per field. On success save, set a message in the session, and redirect (303). On failure go on to the form with the values that were filled in.
3. Fetch the data for the page. After that only printing, with a short function e() for htmlspecialchars.
4. HTML: label with every field, the error next to it with aria-describedby and aria-invalid, a clear message when a list is empty.
5. Check: empty form, too long values, <script> in every field, a wrong token, an id that does not exist or belongs to somebody else.
