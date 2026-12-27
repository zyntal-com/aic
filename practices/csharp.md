---
extensions: .cs, .csproj, .razor, .cshtml, .xaml
words: c#, csharp, .net, dotnet, asp.net, blazor, wpf, winforms, maui, ef, linq, nuget, razor
---
## C# and .NET
- Look at TargetFramework and LangVersion in the .csproj first, and only use what that version has. Follow .editorconfig.
- Modern style: file-scoped namespaces, nullable reference types, records for data, pattern matching, collection expressions, primary constructors, `required` and `init`. Classes are `sealed` unless made for inheritance.
- Names: PascalCase for types and members, camelCase for locals and parameters, _camelCase for private fields, I for interfaces, Async for methods that return a task.
- Nullable: solve warnings by handling null. Do not silence them with `!`. Check arguments of public methods with ArgumentNullException.ThrowIfNull and its relatives.
- Async all the way: never .Result, .Wait() or async void (except event handlers). Accept a CancellationToken and pass it on. Use Task.WhenAll for independent work.
- `using` for everything disposable. One HttpClient for the whole app, or IHttpClientFactory.
- Exceptions are for the exceptional: catch specific types, rethrow with `throw;`, use TryParse and TryGetValue for what is expected to fail.
- LINQ for clarity, a loop when that is clearer. Do not enumerate an IEnumerable twice. Return IReadOnlyList instead of List from public APIs.
- Text that machines read: CultureInfo.InvariantCulture and StringComparison.Ordinal. Use DateTimeOffset or UTC for moments, decimal for money.
- Entity Framework: async queries, AsNoTracking for reading, project with Select, no queries inside loops, migrations for changes.
- ASP.NET Core: dependency injection with the right lifetime (never a scoped service in a singleton), options classes for configuration, ProblemDetails for errors, validation of every input, ILogger with message templates instead of interpolation.
- Generated regular expressions with [GeneratedRegex], and a timeout for patterns on untrusted input.
- Check with `dotnet build`, and `dotnet test` if there are tests. Leave no new warnings.
