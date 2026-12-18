using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Core.Services;
using FluentAssertions;
using NSubstitute;

namespace AgentMemory.Tests.Unit.Services;

public sealed class ActivityCopyTests
{
    [Theory]
    [InlineData("unverified")]
    [InlineData("typed")]
    [InlineData("supported")]
    [InlineData("changed-role")]
    [InlineData("absent")]
    [InlineData("failure")]
    [InlineData("expired")]
    [InlineData("cancelled")]
    [InlineData("other-owner")]
    [InlineData("other-session")]
    [InlineData("other-conversation")]
    [InlineData("tool")]
    [InlineData("partial")]
    [InlineData("overlap")]
    [InlineData("wrong-name")]
    [InlineData("wrong-role")]
    [InlineData("wrong-verb")]
    [InlineData("duplicate")]
    [InlineData("conflicting-copy")]
    [InlineData("one-removed")]
    [InlineData("third")]
    [InlineData("question")]
    [InlineData("source-quote")]
    [InlineData("other-actor")]
    [InlineData("name-prefix")]
    [InlineData("incidental-verb")]
    [InlineData("ambiguous-role")]
    [InlineData("denied")]
    [InlineData("reported")]
    [InlineData("other-parent")]
    [InlineData("late-edit")]
    [InlineData("reader-error")]
    [InlineData("complete-description")]
    [InlineData("fronted")]
    [InlineData("restrictive")]
    [InlineData("wrong-description")]
    [InlineData("extra-speech")]
    [InlineData("other-source")]
    [InlineData("recent-only")]
    [InlineData("relevant-only")]
    [InlineData("split")]
    [InlineData("unequal")]
    [InlineData("one-source")]
    [InlineData("one-source-twice")]
    [InlineData("split-edit")]
    [InlineData("split-denial")]
    [InlineData("split-duplicate")]
    [InlineData("split-wrong-session")]
    [InlineData("split-verified")]
    [InlineData("split-conflict")]
    [InlineData("split-owner-missing")]
    [InlineData("split-owner-duplicate")]
    [InlineData("split-unrelated")]
    [InlineData("visible")]
    [InlineData("visible-disabled")]
    [InlineData("visible-changed")]
    [InlineData("visible-different-person")]
    [InlineData("visible-different-object")]
    [InlineData("visible-future")]
    [InlineData("visible-retired")]
    [InlineData("visible-simultaneous")]
    [InlineData("visible-split")]
    [InlineData("visible-unsupported")]
    [InlineData("visible-supported")]
    [InlineData("visible-foreign")]
    [InlineData("visible-duplicate")]
    [InlineData("visible-failure")]
    [InlineData("visible-mismatch")]
    public async Task Both_user_activities_require_the_same_complete_refusal(string mode)
    {
        const string question = "What does Lana Vale's sister repair?";
        var request = new RecallRequest
        {
            Query = mode == "question" ? "Nina West repairs horns." : question,
            Question = mode switch
            {
                "typed" => "Which instruments does Lana Vale's sister repair?",
                "wrong-name" => "What does Dana Vale's sister repair?",
                "wrong-role" => "What does Lana Vale's cousin repair?",
                "wrong-verb" => "What does Lana Vale's sister play?",
                _ => question
            },
            UserId = "owner", SessionId = "session"
        };
        static Message Turn(string id, string content, int turn) => new()
        {
            MessageId = id, Content = content, Role = "user", ConversationId = "conversation",
            SessionId = "session", TimestampUtc = DateTimeOffset.UnixEpoch.AddMinutes(turn), Embedding = [1]
        };
        static Fact Hit(string id, string subject, string predicate, string value, Message source) => new()
        {
            FactId = id, OwnerId = "owner", Subject = subject, Predicate = predicate, Object = value,
            SourceMessageIds = [source.MessageId], CreatedAtUtc = source.TimestampUtc, Confidence = 1,
            Metadata = new Dictionary<string, object> { ["source_quote_start"] = 0, ["source_quote_end"] = source.Content.Length }
        };
        var intro = Turn("intro", "Lana Vale's sister is Nina West.", 1);
        var first = Turn("first", "Nina West repairs horns.", 2);
        var last = Turn("last", "Another Nina West repairs flutes.", 3);
        bool warn = mode.StartsWith("visible", StringComparison.Ordinal);
        if (warn) last = last with { Content = "As I recall, another Nina West repairs flutes." };
        last = mode switch
        {
            "other-actor" => last with { Content = "Nina West says Sam Wood repairs flutes." },
            "name-prefix" => last with { Content = "Nina Westford repairs flutes." },
            "incidental-verb" => last with { Content = "Nina West never repairs flutes." },
            "denied" or "split-denial" => last with { Content = "I deny that Nina West repairs flutes." },
            "reported" => last with { Content = "Sam Wood told me Nina West repairs flutes." },
            "complete-description" => last with { Content = "Correction: Nina West, the sister I mentioned, repairs flutes." },
            "fronted" => last with { Content = "Back to Lana Vale’s sister, Nina West repairs flutes." },
            "restrictive" => last with { Content = "That same sister, Nina West, repairs flutes." },
            "wrong-description" => last with { Content = "Nina West, the cousin I mentioned, repairs flutes." },
            "extra-speech" => last with { Content = "That same sister, Nina West, maybe repairs flutes." },
            "other-source" => last with { Content = "Back to Anna Dale’s sister, Nina West repairs flutes." },
            _ => last
        };
        var role = Hit("link", "Lana Vale", "sister", "Nina West", intro);
        var one = Hit("one", "Nina West", "repairs", "horns", first);
        var two = Hit("two", "Nina West", "repairs", "flutes", last);
        two = mode switch
        {
            "other-owner" or "visible-foreign" => two with { OwnerId = "other" },
            "source-quote" => two with { Metadata = new Dictionary<string, object>() },
            "overlap" => two with { SourceMessageIds = [first.MessageId] },
            _ => two
        };
        last = mode switch
        {
            "other-session" or "split-wrong-session" => last with { SessionId = "elsewhere" },
            "other-conversation" => last with { ConversationId = "other" },
            "tool" => last with { ToolCallIds = ["tool"] },
            "partial" => last with { Content = last.Content + " More." },
            "visible-different-person" => last with { Content = last.Content.Replace("Nina West", "Nina Ward", StringComparison.Ordinal) },
            "visible-different-object" => last with { Content = last.Content.Replace("flutes", "organs", StringComparison.Ordinal) },
            "visible-future" => last with { TimestampUtc = DateTimeOffset.UtcNow.AddDays(1) },
            "visible-retired" => last with { InvalidatedAtUtc = DateTimeOffset.UtcNow },
            "visible-simultaneous" => last with { TimestampUtc = first.TimestampUtc },
            _ => last
        };
        var repo = Substitute.For<IRelatedPersonRepository>();
        repo.ReadLivePersonHitsAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<IReadOnlyList<string>>(),
            Arg.Any<string>(), Arg.Any<DateTimeOffset>(), Arg.Any<ReviewedActionCheck>(), null, Arg.Any<CancellationToken>())
            .Returns(_ => mode switch
            {
                "failure" => Task.FromException<IReadOnlyList<Fact>>(new InvalidOperationException()),
                "supported" or "split-verified" or "visible-supported" => Task.FromResult<IReadOnlyList<Fact>>([role, one]),
                "changed-role" => Task.FromResult<IReadOnlyList<Fact>>([role with { Predicate = "friend" }]),
                "absent" or "visible-unsupported" => Task.FromResult<IReadOnlyList<Fact>>([]),
                _ => Task.FromResult<IReadOnlyList<Fact>>([role])
            });
        Fact[] ranked = mode == "third" ? [role, one, two, one with { FactId = "three", Object = "drums" }] : [role, one, two];
        if (mode == "ambiguous-role")
            ranked = [.. ranked, role with { FactId = "rival", Object = "Anna Dell" }];
        Fact[] removed = mode == "one-removed" ? [one] : [one, two];
        Message[] recent = mode == "duplicate" ? [intro, first, last, last] : [intro, first, last];
        Message[] relevant = [mode == "conflicting-copy" ? last with { Content = "Another Nina West repairs pianos." } : last, first, intro];
        Message[] originals = [intro, first, last];
        if (mode == "visible-split") { recent = [first]; relevant = [last]; }
        if (mode == "visible-mismatch") relevant = [last with { Content = "Changed." }, first];
        if (mode == "recent-only") relevant = [];
        if (mode == "relevant-only") recent = [];
        if (mode == "unequal") recent = [last];
        if (mode is "one-source" or "one-source-twice")
        {
            recent = [first];
            relevant = mode == "one-source" ? [] : [first];
        }
        if (mode.StartsWith("split", StringComparison.Ordinal))
        {
            recent = mode == "split-duplicate" ? [first, first] : [first];
            relevant = mode == "split-conflict" ? [last, first with { Content = "Changed." }] : [last];
            if (mode == "split-unrelated") relevant = [last, last with { MessageId = "other" }];
        }
        var reader = Substitute.For<IOwnedMessageReader>();
        reader.GetOwnedRecentAsync("owner", "session", 32, null, Arg.Any<CancellationToken>()).Returns(_ => mode switch
        {
            "other-parent" or "split-owner-missing" => Task.FromResult<IReadOnlyList<Message>>([first]),
            "split-owner-duplicate" or "visible-duplicate" => Task.FromResult<IReadOnlyList<Message>>([first, last, last]),
            "visible-changed" => Task.FromResult<IReadOnlyList<Message>>([first, last with { Content = "Changed." }]),
            "late-edit" or "split-edit" => Task.FromResult<IReadOnlyList<Message>>([first, last with { Content = "Another Nina West repairs pianos." }]),
            "reader-error" or "visible-failure" => Task.FromException<IReadOnlyList<Message>>(new InvalidOperationException()),
            _ => Task.FromResult<IReadOnlyList<Message>>(originals)
        });
        Task<(IReadOnlyList<Message> Recent, IReadOnlyList<Message> Relevant, bool Omitted, bool Visible)> Act() =>
            MemoryContextAssembler.OmitActivityCopiesAsync(request, "owner", ranked, removed, recent, relevant,
                repo, reader, TimeProvider.System, mode == "expired" ? TimeSpan.Zero : null,
                warn && mode != "visible-disabled", new CancellationToken(mode == "cancelled"));
        if (mode == "cancelled")
        {
            Func<Task> act = Act;
            await act.Should().ThrowAsync<OperationCanceledException>();
            return;
        }
        var result = await Act();
        result.Visible.Should().Be(mode is "visible" or "visible-split");
        if (mode == "visible-disabled")
        {
            repo.ReceivedCalls().Should().BeEmpty();
            reader.ReceivedCalls().Should().BeEmpty();
        }
        if (mode is not ("unverified" or "typed" or "complete-description" or "fronted" or "restrictive" or
                         "recent-only" or "relevant-only" or "split" or "unequal" or "split-unrelated"))
        {
            result.Recent.Should().BeSameAs(recent);
            result.Relevant.Should().BeSameAs(relevant);
            result.Omitted.Should().BeFalse();
            return;
        }
        result.Omitted.Should().BeTrue();
        string excerpt = last.Content[..^" repairs flutes.".Length] + " […]";
        string Expected(Message m) => m.MessageId switch
        {
            "intro" => intro.Content, "first" => "Nina West […]", "last" => excerpt,
            "other" => last.Content, _ => throw new InvalidOperationException()
        };
        result.Recent.Select(m => m.Content).Should().Equal(recent.Select(Expected));
        result.Relevant.Select(m => m.Content).Should().Equal(relevant.Select(Expected));
        result.Recent.Concat(result.Relevant).Where(m => m.MessageId is "first" or "last").Should().OnlyContain(m => m.Embedding == null);
        if (mode == "split-unrelated") result.Relevant[1].Should().BeSameAs(relevant[1]);
        originals[1].Content.Should().Be("Nina West repairs horns.");
        originals[2].Content.Should().Be(last.Content);
        originals.Should().OnlyContain(m => m.Embedding != null);
    }
}
