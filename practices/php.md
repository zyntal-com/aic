---
extensions: .php, .phtml
words: php, laravel, symfony, composer, wordpress, blade, phpunit, pest, twig
---
## PHP
- Look in composer.json for the PHP version and the framework, and follow the conventions of that framework.
- `declare(strict_types=1);` at the top of new files. Types for every parameter, property and return value. No closing `?>` in files with only PHP.
- PSR-12 / PER coding style, PSR-4 autoloading: one class per file, namespace equal to the folder.
- Modern PHP (8.1+): constructor promotion, readonly, enums instead of constants, match, named arguments, null-safe `?->`, first-class callables. Compare with `===`.
- Database: PDO or the framework's query builder, always with prepared statements. ERRMODE_EXCEPTION, EMULATE_PREPARES false, utf8mb4. Transactions for changes that belong together.
- Output: escape at the moment of printing with htmlspecialchars($x, ENT_QUOTES | ENT_SUBSTITUTE, 'UTF-8') or the escaping of the template engine. For JavaScript use json_encode with JSON_HEX_TAG | JSON_THROW_ON_ERROR.
- Forms: a CSRF token on everything that changes something, redirect after POST, validate on the server with filter_var or the validator of the framework.
- Passwords with password_hash and password_verify, tokens with random_bytes, compare secrets with hash_equals. session_regenerate_id(true) after login. Cookies HttpOnly, Secure and SameSite.
- Uploads: check size and real type (finfo), generate the file name yourself, store outside the web root. Never include or open a path from user input.
- Never unserialize() untrusted data, no eval, no extract, no @ to silence errors. Throw exceptions, log the details, and show the user a neutral message.
- Keep logic out of templates: first handle the request and fetch the data, then print.
- mb_ functions for text, DateTimeImmutable for dates.
- Check with `php -l file`, and PHPUnit, Pest or PHPStan if the project has them.
