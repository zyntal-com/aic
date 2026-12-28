# Style

How your code should look, for every language. `/settings`, tab **Style**, or `/style`.

- **free** is the standard everywhere: the agents follow the style of the project.
- **✓** means that aic itself checks every new line, and sends mistakes straight back to the worker. The others are instructions, which a small model
  can overlook.
- **Save choices for** decides whether a choice counts for *all projects* or only *this project*. The one for this project goes first.
- **All at once**, on top of every language and of the page, sets everything in one go: *recommended* is what is usual in that language, *fill in the rest* keeps
  what you chose, and *free* takes it all away. Change single ones afterwards.

These choices are not in `options.json`. You can add your own: see [Making it yours](../customising.md#style).

![The tab Style in the settings](../images/settings-style.png)

## All languages

### Language of comments

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| English |  | Write all comments and documentation in English. |
| Danish |  | Write all comments and documentation in Danish. |
| as the user |  | Write comments in the language that the user writes in. |

### How many comments

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| almost none |  | Write no comments, except for what would surprise an experienced reader. Documentation comments that are asked for elsewhere stay. |
| why only |  | Comment only why something is done, never what the code does. |
| many |  | Explain every block of code with a short comment, so that a beginner can follow it. |

### Tests

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| always |  | Write or extend automated tests with every change of behaviour, in the test framework of the project. |
| only when asked |  | Do not add test files unless the task asks for them. |

### Length of functions

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| short |  | Keep functions under about 30 lines. Split longer ones into well-named parts. |
| very short |  | Keep functions under about 15 lines. |

### New packages

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| never |  | Never add a package or library. Use what the language and the project already have. |
| only when needed |  | Add a package only when writing it yourself would be unreasonable, and say so in the report. |

## C#

For `.cs`.

### XML comments

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| public | ✓ | Put an XML documentation comment (/// &lt;summary&gt;) above every public and protected type and member, with &lt;param&gt;, &lt;returns&gt; and &lt;exception&gt; where they say something useful. |
| everything | ✓ | Put an XML documentation comment (/// &lt;summary&gt;) above every type and every member, also private ones, with &lt;param&gt;, &lt;returns&gt; and &lt;exception&gt; where they say something useful. |
| none | ✓ | Do not write XML documentation comments. |

### var or types

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| always the type | ✓ | Always write the explicit type, never var. |
| var when obvious |  | Use var only when the type is visible on the same line. Otherwise write the type. |
| always var |  | Use var for all local variables where the language allows it. |

### Braces

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| always | ✓ | Always put braces around the body of if, else, for, foreach, while and using, also for one line. |
| not for one line |  | Leave out the braces around a body of one single line. |

### Namespaces

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| one line | ✓ | Use file-scoped namespaces: namespace A.B; |
| with braces | ✓ | Use namespaces with braces. |

### Private fields

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| _name |  | Name private fields _camelCase. |
| name | ✓ | Name private fields camelCase without an underscore, and use this. where needed. |
| m_name |  | Name private fields m_camelCase. |

### Short members with =>

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| where possible |  | Write members that are one expression with =&gt;. |
| properties only |  | Use =&gt; for properties only, and a block for methods. |
| never | ✓ | Never use =&gt; for members. Always write a block. |

### #region

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| never | ✓ | Never use #region. |
| in large classes |  | Group the members of large classes with #region. |

### Names of async methods

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| with Async |  | End the names of methods that return a Task with Async. |
| without Async |  | Do not end the names of methods with Async. |

### Indentation

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| 4 spaces | ✓ | Indent with 4 spaces, never with tabs. |
| 2 spaces | ✓ | Indent with 2 spaces, never with tabs. |
| tabs | ✓ | Indent with tabs. |

### Longest line

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| 100 | ✓ | Keep lines at most 100 characters long. |
| 120 | ✓ | Keep lines at most 120 characters long. |
| 140 | ✓ | Keep lines at most 140 characters long. |

## CSS

For `.css`, `.scss`, `.less`.

### Colours

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| hex |  | Write colours as #rrggbb. |
| hsl | ✓ | Write colours with hsl(). |
| oklch | ✓ | Write colours with oklch(). |

### Variables

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| for all colours | ✓ | Put every colour in a custom property on :root, and use only those elsewhere. |

### Names of classes

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| BEM |  | Name classes by BEM: block__element--modifier. |
| kebab-case |  | Name classes in kebab-case, short and by meaning. |
| utility classes |  | Prefer the utility classes of the framework in the project over new classes. |

### Nesting

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| yes |  | Use native nesting, at most two levels deep. |
| no |  | Do not nest rules. |

### Order of properties

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| alphabetical |  | Put properties in alphabetical order. |
| by kind |  | Order properties by kind: position, layout, size, text, colours, other. |

### !important

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| never | ✓ | Never use !important. |

### Comments per section

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| yes |  | Start every section of the style sheet with a comment that names it. |

### Indentation

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| 2 spaces | ✓ | Indent with 2 spaces, never with tabs. |
| 4 spaces | ✓ | Indent with 4 spaces, never with tabs. |
| tabs | ✓ | Indent with tabs. |

## HTML

For `.html`, `.htm`, `.cshtml`, `.razor`.

### Inline style and script

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| never | ✓ | Never use style attributes or inline event handlers such as onclick. |

### Empty elements

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| &lt;br&gt; | ✓ | Write empty elements without a slash: &lt;br&gt;, &lt;img&gt;. |
| &lt;br /&gt; |  | Close empty elements with a slash: &lt;br /&gt;, &lt;img /&gt;. |

### Comments per section

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| yes |  | Mark every large part of the page with a comment. |

### Indentation

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| 2 spaces | ✓ | Indent with 2 spaces, never with tabs. |
| 4 spaces | ✓ | Indent with 4 spaces, never with tabs. |
| tabs | ✓ | Indent with tabs. |

## JavaScript and TypeScript

For `.js`, `.mjs`, `.cjs`, `.jsx`, `.ts`, `.tsx`.

### Semicolons

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| always | ✓ | End statements with a semicolon. |
| never | ✓ | Leave out semicolons. |

### Quotes

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| single |  | Use single quotes for text. |
| double |  | Use double quotes for text. |

### JSDoc

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| exported | ✓ | Put a JSDoc block above every exported function and class, with @param and @returns. |
| every function | ✓ | Put a JSDoc block above every function and class, with @param and @returns. |

### Functions

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| arrow functions |  | Write functions as const name = () =&gt; {}, except where this or hoisting is needed. |
| function |  | Write named functions with function, and use arrow functions only as arguments. |

### Braces

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| always | ✓ | Always put braces around the body of if, else, for and while. |

### Variables

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| const and let | ✓ | Use const, and let only for what changes. Never var. |

### any in TypeScript

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| never | ✓ | Never use the type any. Use unknown and narrow it. |

### Indentation

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| 2 spaces | ✓ | Indent with 2 spaces, never with tabs. |
| 4 spaces | ✓ | Indent with 4 spaces, never with tabs. |
| tabs | ✓ | Indent with tabs. |

### Longest line

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| 80 | ✓ | Keep lines at most 80 characters long. |
| 100 | ✓ | Keep lines at most 100 characters long. |
| 120 | ✓ | Keep lines at most 120 characters long. |

## PHP

For `.php`, `.phtml`.

### PHPDoc

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| public | ✓ | Put a PHPDoc block above every class and every public function, with @param, @return and @throws. |
| only what types cannot say |  | Write PHPDoc only for what the types cannot say, such as array&lt;int, User&gt;. |

### strict_types

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| always | ✓ | Start every PHP file with declare(strict_types=1); |

### Quotes

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| single |  | Use single quotes, unless something is filled in. |
| double |  | Use double quotes. |

### Braces of functions and classes

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| new line | ✓ | Put the opening brace of classes and functions on a new line (PSR-12). |
| same line |  | Put the opening brace of classes and functions on the same line. |

### Names of variables and functions

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| camelCase |  | Use camelCase for variables, functions and methods. |
| snake_case |  | Use snake_case for variables and functions. |

### Arrays

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| short | ✓ | Write arrays as [], never as array(). |

### Printing in HTML

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| &lt;?= ?&gt; |  | Print in templates with &lt;?= ?&gt;, and use if: endif; and foreach: endforeach;. |
| echo |  | Print with echo. |

### Indentation

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| 4 spaces | ✓ | Indent with 4 spaces, never with tabs. |
| 2 spaces | ✓ | Indent with 2 spaces, never with tabs. |
| tabs | ✓ | Indent with tabs. |

### Longest line

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| 100 | ✓ | Keep lines at most 100 characters long. |
| 120 | ✓ | Keep lines at most 120 characters long. |
| 140 | ✓ | Keep lines at most 140 characters long. |

## PowerShell

For `.ps1`, `.psm1`.

### Help

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| always | ✓ | Start every script with comment-based help: .SYNOPSIS, .DESCRIPTION, .PARAMETER and .EXAMPLE. |

### Braces

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| same line | ✓ | Put the opening brace on the same line. |
| new line |  | Put the opening brace on a new line. |

### Aliases

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| never | ✓ | Never use aliases such as ls, %, ? or where. |

### Indentation

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| 4 spaces | ✓ | Indent with 4 spaces, never with tabs. |
| 2 spaces | ✓ | Indent with 2 spaces, never with tabs. |
| tabs | ✓ | Indent with tabs. |

### Longest line

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| 100 | ✓ | Keep lines at most 100 characters long. |
| 120 | ✓ | Keep lines at most 120 characters long. |
| 140 | ✓ | Keep lines at most 140 characters long. |

## Python

For `.py`.

### Docstrings

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| public | ✓ | Write a docstring for every module, class and public function. |
| everything | ✓ | Write a docstring for every module, class and function. |

### Style of docstrings

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| Google |  | Write docstrings in Google style, with Args, Returns and Raises. |
| NumPy |  | Write docstrings in NumPy style. |
| one line |  | Keep docstrings to one line where possible. |

### Type hints

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| always | ✓ | Give every parameter and every return value a type hint. |

### Quotes

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| double |  | Use double quotes for text. |
| single |  | Use single quotes for text. |

### Filling in text

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| f-strings | ✓ | Use f-strings, not % or format(). |

### Indentation

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| 4 spaces | ✓ | Indent with 4 spaces, never with tabs. |
| 2 spaces | ✓ | Indent with 2 spaces, never with tabs. |
| tabs | ✓ | Indent with tabs. |

### Longest line

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| 79 | ✓ | Keep lines at most 79 characters long. |
| 88 | ✓ | Keep lines at most 88 characters long. |
| 100 | ✓ | Keep lines at most 100 characters long. |
| 120 | ✓ | Keep lines at most 120 characters long. |

## SQL

For `.sql`.

### Keywords

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| UPPERCASE | ✓ | Write SQL keywords in uppercase. |
| lowercase | ✓ | Write SQL keywords in lowercase. |

### Names

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| snake_case |  | Name tables and columns in snake_case. |
| PascalCase |  | Name tables and columns in PascalCase. |

### Names of tables

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| plural |  | Name tables in the plural: orders. |
| singular |  | Name tables in the singular: order. |

### SELECT *

| Choice | | What the agents are told |
|---|:---:|---|
| free |  | nothing: follow the project |
| never | ✓ | Never use SELECT *. |
