namespace AiCoding.Online;

/// <summary>What one request used, as the service counted it.</summary>
/// <param name="Input">Read for the full price.</param>
/// <param name="Cached">Read from what the service still had.</param>
/// <param name="Written">Read, and kept by the service for the next time.</param>
/// <param name="WrittenLong">The same for an hour instead of minutes, which costs twice as much as reading.</param>
sealed record Usage(int Input, int Cached, int Written, int Output, int WrittenLong = 0)
{
    /// <summary>How long the conversation is now.</summary>
    public int Length => Input + Cached + Written + WrittenLong + Output;
}

/// <summary>
/// Counts what the online models cost in this conversation, and stops at the limit of the user. It counts with the prices of our
/// list, so the bill of the service can be a little different.
/// </summary>
/// <param name="askMore">Asks the user whether it may go on, at this many dollars. Null when nobody is there.</param>
sealed class Ledger(Options options, Func<string, CancellationToken, Task<bool>>? askMore = null)
{
    readonly Lock _lock = new();
    readonly SemaphoreSlim _asking = new(1);
    double _spent, _allowed = -1;
    int _tokens;
    long _written;
    bool _unknown;

    /// <summary>Tokens that online models wrote since the start.</summary>
    public long Written { get { lock (_lock) return _written; } }

    public double Spent { get { lock (_lock) return _spent; } }

    /// <summary>Tokens of all online requests together.</summary>
    public int Tokens { get { lock (_lock) return _tokens; } }

    /// <summary>A few words for the status line. Empty when nothing was used.</summary>
    public string Told
    {
        get
        {
            lock (_lock)
                return _tokens == 0 ? "" : _spent == 0 && !_unknown ? $"{_tokens / 1000.0:F0}k tokens" : $"{(_unknown ? "over " : "")}${_spent.ToString(_spent < 0.1 ? "0.000" : "0.00", System.Globalization.CultureInfo.InvariantCulture)}";
        }
    }

    public void Add(OnlineModel model, Usage usage, DateOnly? today = null)
    {
        var price = model.PriceNow(usage.Length - usage.Output, today ?? DateOnly.FromDateTime(DateTime.Now));
        lock (_lock)
        {
            _tokens += usage.Length;
            _written += usage.Output;
            if (price != null) _spent += (usage.Input * price.Input + usage.Cached * price.Cached + usage.Written * price.CacheWrite + usage.WrittenLong * price.Input * 2 + usage.Output * price.Output) / 1e6;
            // The own server and the ChatGPT plan cost nothing extra. Of the rest it has to be said.
            else if (model.Service != Service.Server && model.Service != Service.ChatGpt) _unknown = true;
        }
    }

    /// <summary>Waits for the user when the limit was reached. Throws when it may not go on.</summary>
    public async Task Demand(CancellationToken cancel)
    {
        if (options.SpendingLimit <= 0 || !IsOver()) return;
        await _asking.WaitAsync(cancel);
        try
        {
            // Somebody else may have asked in the meantime.
            if (!IsOver()) return;
            var spent = Spent.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
            if (askMore == null || !await askMore($"The online models cost about ${spent} in this conversation, and your limit is ${options.SpendingLimit:0.##}. Go on for as much again?", cancel))
                throw new InvalidOperationException($"Stopped at your limit: the online models cost about ${spent} in this conversation. Raise the limit in /settings, tab Online, or begin a new conversation with /new.");
            lock (_lock) _allowed = _spent + options.SpendingLimit;
        }
        finally { _asking.Release(); }

        bool IsOver() { lock (_lock) return _spent >= Math.Max(options.SpendingLimit, _allowed); }
    }

    /// <summary>A new conversation begins at nothing.</summary>
    public void Clear() { lock (_lock) (_spent, _allowed, _tokens, _unknown) = (0, -1, 0, false); }
}
