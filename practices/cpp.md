---
extensions: .c, .h, .cpp, .hpp, .cc, .cxx
words: c++, cpp, cmake, win32
---
## C and C++
- C++20 or what the project uses. RAII for everything: unique_ptr by default, shared_ptr only for real sharing, no naked new and delete.
- string_view and span for reading, const wherever possible, references for what cannot be null, [[nodiscard]], enum class, constexpr, override.
- Rule of zero. No undefined behaviour: check bounds, initialise everything, avoid signed overflow and dangling references, take care with iterators that become invalid.
- C: check every return value, size of buffers with every write (snprintf), one place to clean up.
- Windows: the wide (W) functions, RAII around handles, check GetLastError at once.
- Compile with /W4 or -Wall -Wextra, without new warnings.
