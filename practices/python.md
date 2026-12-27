---
extensions: .py, .pyi
words: python, django, flask, fastapi, pandas, pytest, numpy, pip
---
## Python
- Look in pyproject.toml or requirements.txt for the version and the tools (ruff, black, mypy, pytest) and follow them.
- PEP 8: snake_case for functions and variables, PascalCase for classes, UPPER_CASE for constants, imports at the top in three groups, no wildcard imports.
- Type hints on every public function, in the modern form: `list[str]`, `X | None`. Dataclasses (often frozen, with slots) or Pydantic for structured data instead of loose dicts.
- pathlib for paths, f-strings for text, `with` for files, locks and connections, `encoding="utf-8"` on every open().
- Never a mutable default argument. Compare with None using `is`. Comprehensions when they stay readable, generators for large data, enumerate and zip instead of index counting.
- Catch specific exceptions, never a bare except. `raise ... from error` keeps the cause. `logging` instead of print in applications and libraries.
- subprocess.run with a list, check=True and without shell=True. No eval, no pickle and no yaml.load on untrusted data. SQL with parameters.
- async only when the libraries support it, and never a blocking call inside it. timezone-aware datetimes, `secrets` for tokens, Decimal for money.
- `if __name__ == "__main__":` calls main(). Use argparse for command-line options.
- Django and FastAPI: validation in forms, serializers or models; select_related and prefetch_related against queries in loops; settings from the environment.
- Tests with pytest: small functions, fixtures, parametrize. Check with `python -m py_compile file` and `python -m pytest`.
