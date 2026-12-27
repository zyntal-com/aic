---
extensions: .feature
words: test, tests, testing, unittest, xunit, nunit, mstest, phpunit, pytest, jest, vitest, playwright
---
## Tests
- Use the test framework and the style that the project already has.
- Test behaviour through the public interface, not the inside. One reason to fail per test. The name says the situation and the expected result.
- Arrange, act, assert. Cover the normal case, the borders (empty, one, many, maximum), and the errors.
- Independent and repeatable: no order, no real clock, network or random values, and temporary folders that are cleaned up.
- Fake only what is slow or outside. For a bug: first a test that fails, then the repair.
