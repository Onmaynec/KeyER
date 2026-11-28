namespace KeyER;

/// <summary>
/// Code-mode typing based on a lossless lexical plan. The engine never changes
/// code syntax or relies on unobserved IDE completion behavior.
/// </summary>
internal sealed partial class HumanizerPlanner
{
    private async Task RunCodeAsync(string source, TypingProfile profile, string? filename, CodeAnalyzer.Language language, CancellationToken token)
    {
        var plan = CodeAnalyzer.Analyze(source, filename, language);
        var random = _random;
        var behavior = new HumanBehaviorModel(profile, random);
        var motor = new HumanMotorModel(profile, random);
        var done = 0;
        var previousSource = '\0';

        foreach (var line in plan.Lines)
        {
            await CheckpointAsync(token);

            if (line.Number > 1)
            {
                await KeyAsync(Keys.Enter, token);
                done++;
                previousSource = '\n';
                await ReportProgressAsync(done, source.Length, token);

                // The editor controls auto-indent. No automatic "smart" deletion
                // is possible without reading its current state (future v0.4).
                if (profile.ClearAutoIndent && line.Text.Length > 0)
                {
                    await KeyAsync(Keys.Home, token);
                    await KeyAsync(Keys.Home, token);
                    await ChordAsync(Keys.ShiftKey, Keys.End, token);
                }
                if (profile.EnableContextPauses)
                    await PauseAsync(Math.Clamp(profile.CodeLinePauseMilliseconds, 0, 10000), token);
                if (!profile.EnableRhythm)
                    await PauseAsync(motor.NextDelay('\n', previousSource, 0,
                        focusFactor: behavior.NextSpeedFactor()), token);
            }

            await LinePauseAsync(line, profile, random, token);
            if (line.Kind is CodeAnalyzer.LineKind.Function or CodeAnalyzer.LineKind.Type or
                CodeAnalyzer.LineKind.Control)
            {
                var thinking = behavior.NextThinkingPauseMilliseconds();
                if (thinking > 0)
                {
                    await PauseAsync(thinking, token);
                    motor.OnRest(thinking);
                }
            }

            // Lexical tokens may cut through a Unicode grapheme. Preserve
            // the whole line and avoid caret-based edits in that case.
            var compound = UnicodeElements.CompoundLengths(line.Text);
            if (compound is not null)
            {
                for (var i = 0; i < line.Text.Length;)
                {
                    var length = compound[i];
                    var c = line.Text[i];
                    if (length > 1)
                        await ElementAsync(line.Text.Substring(i, length), token);
                    else await CharacterAsync(c, token);
                    i += length;
                    done += length;
                    await ReportProgressAsync(done, source.Length, token);
                    await PauseAsync(motor.NextDelay(c, previousSource, 0,
                        focusFactor: behavior.NextSpeedFactor()), token);
                    previousSource = c;
                }
                continue;
            }

            foreach (var part in line.Tokens)
            {
                var index = 0;
                while (index < part.Text.Length)
                {
                    await CheckpointAsync(token);
                    var c = part.Text[index];
                    var hesitation = motor.NextHesitation(c, previousSource, isCode: true);
                    if (hesitation > 0)
                        await PauseAsync(hesitation, token);

                    // Mistakes are restricted to identifier/keyword letters. No
                    // syntax, indentation, literal or comment is deliberately corrupted.
                    if (profile.TypoPercent > 0 &&
                        part.Kind is CodeAnalyzer.TokenKind.Identifier or CodeAnalyzer.TokenKind.Keyword &&
                        CanMistype(c) && motor.ShouldMistype(c, previousSource,
                            part.Text.Length, profile.TypoPercent))
                    {
                        // Pass token-local text: delayed corrections cannot escape
                        // into another token or cross punctuation.
                        var used = await MistypeAndCorrectAsync(part.Text, index, done,
                            profile, TypingMode.Code, random, false, token, motor);
                        index += used;
                        done += used;
                    }
                    else
                    {
                        await CharacterAsync(c, token);
                        index++;
                        done++;
                    }

                    var factor = part.Kind switch
                    {
                        CodeAnalyzer.TokenKind.Identifier => 100.0 / profile.CodeIdentifierSpeedPercent,
                        CodeAnalyzer.TokenKind.Keyword => 1.15,
                        CodeAnalyzer.TokenKind.String => 100.0 / profile.CodeStringSpeedPercent,
                        CodeAnalyzer.TokenKind.Comment => 100.0 / profile.CodeCommentSpeedPercent,
                        CodeAnalyzer.TokenKind.Number => 1.2,
                        CodeAnalyzer.TokenKind.Punctuation => 1.25,
                        CodeAnalyzer.TokenKind.Operator => 1.15,
                        _ => 1.0
                    };
                    var effectiveChar = part.Text[index - 1];
                    var wordLength = part.Kind is CodeAnalyzer.TokenKind.Identifier or
                        CodeAnalyzer.TokenKind.Keyword ? part.Text.Length : 0;
                    await PauseAsync(motor.NextDelay(effectiveChar, previousSource, wordLength,
                        contextFactor: factor, focusFactor: behavior.NextSpeedFactor()), token);
                    previousSource = effectiveChar;

                    if (done % 4 == 0 || index == part.Text.Length)
                        await ReportProgressAsync(done, source.Length, token);
                }

                // Reversible, meaningful caret action on identifiers: select the
                // last few letters and type them again, like a local re-edit.
                // Disabled by default to minimize interactions with autocomplete.
                if (part.Kind == CodeAnalyzer.TokenKind.Identifier &&
                    part.Text.Length >= 3 && part.Text.All(char.IsLetterOrDigit) &&
                    random.Next(100) < profile.CodeReviewPercent)
                {
                    var count = random.Next(1, Math.Min(3, part.Text.Length) + 1);
                    for (var k = 0; k < count; k++)
                        await ChordAsync(Keys.ShiftKey, Keys.Left, token);
                    foreach (var ch in part.Text[^count..])
                        await CharacterAsync(ch, token);
                }

                if (profile.EnableContextPauses && part.Kind == CodeAnalyzer.TokenKind.Punctuation &&
                    part.Text.IndexOfAny([';', '{', '}', ':']) >= 0)
                {
                    var pause = profile.CodeSyntaxPauseMilliseconds +
                                random.Next(0, 90);
                    await PauseAsync(pause, token);
                }
                else if (profile.EnableContextPauses && part.Kind == CodeAnalyzer.TokenKind.Comment &&
                         part.Text.Length >= 12)
                {
                    await PauseAsync(Math.Min(300, profile.CodeSyntaxPauseMilliseconds), token);
                }

                if (random.NextDouble() * 100 < (double)profile.LongPausePercent)
                {
                    var rest = random.Next(profile.PauseMinMilliseconds,
                        profile.PauseMaxMilliseconds + 1);
                    await PauseAsync(rest, token);
                    behavior.OnRest(rest);
                    motor.OnRest(rest);
                }

                // Review only an ordinary identifier, without Ctrl/Alt or Home/End.
                if (part.Kind == CodeAnalyzer.TokenKind.Identifier &&
                    part.Text.Length >= 3 && part.Text.All(IsReviewableCodeUnit) &&
                    behavior.ShouldReview())
                    await ReviewPreviousAsync(part.Text.Length, behavior, random, token);

                var attention = behavior.NextAttentionBreakMilliseconds();
                if (attention > 0)
                {
                    await PauseAsync(attention, token);
                    motor.OnRest(attention);
                }
            }
        }

        await ReportProgressAsync(source.Length, source.Length, token);
    }

    private Task LinePauseAsync(CodeAnalyzer.Line line, TypingProfile profile,
        Random random, CancellationToken token)
    {
        if (!profile.EnableContextPauses) return Task.CompletedTask;
        var basePause = line.Kind switch
        {
            CodeAnalyzer.LineKind.Type or CodeAnalyzer.LineKind.Function =>
                profile.CodeFunctionPauseMilliseconds,
            CodeAnalyzer.LineKind.Control or CodeAnalyzer.LineKind.Block =>
                profile.CodeBlockPauseMilliseconds,
            CodeAnalyzer.LineKind.Comment => profile.CodeSyntaxPauseMilliseconds,
            CodeAnalyzer.LineKind.Import => profile.CodeSyntaxPauseMilliseconds / 2,
            CodeAnalyzer.LineKind.Blank => 0,
            _ => 0
        };
        var depthCost = Math.Min(line.Depth, 8) * 18;
        var milliseconds = basePause + depthCost;
        return milliseconds > 0 ? PauseAsync(milliseconds + random.Next(0, 70), token)
                                : Task.CompletedTask;
    }
}
