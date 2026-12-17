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
        last = mode switch
        {
            "other-actor" => last with { Content = "Nina West says Sam Wood repairs flutes." },
            "name-prefix" => last with { Content = "Nina Westford repairs flutes." },
            "incidental-verb" => last with { Content = "Nina West never repairs flutes." },
            "denied" => last with { Content = "I deny that Nina West repairs flutes." },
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
            "other-owner" => two with { OwnerId = "other" },
            "source-quote" => two with { Metadata = new Dictionary<string, object>() },
            "overlap" => two with { SourceMessageIds = [first.MessageId] },
            _ => two
        };
        last = mode switch
        {
            "other-session" => last with { SessionId = "elsewhere" },
            "other-conversation" => last with { ConversationId = "other" },
            "tool" => last with { ToolCallIds = ["tool"] },
            "partial" => last with { Content = last.Content + " More." },
            _ => last
        };
        var repo = Substitute.For<IRelatedPersonRepository>();
        repo.ReadLivePersonHitsAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<IReadOnlyList<string>>(),
            Arg.Any<string>(), Arg.Any<DateTimeOffset>(), Arg.Any<ReviewedActionCheck>(), Arg.Any<CancellationToken>())
            .Returns(_ => mode switch
            {
                "failure" => Task.FromException<IReadOnlyList<Fact>>(new InvalidOperationException()),
                "supported" => Task.FromResult<IReadOnlyList<Fact>>([role, one]),
                "changed-role" => Task.FromResult<IReadOnlyList<Fact>>([role with { Predicate = "friend" }]),
                "absent" => Task.FromResult<IReadOnlyList<Fact>>([]),
                _ => Task.FromResult<IReadOnlyList<Fact>>([role])
            });
        Fact[] ranked = mode == "third" ? [role, one, two, one with { FactId = "three", Object = "drums" }] : [role, one, two];
        if (mode == "ambiguous-role")
            ranked = [.. ranked, role with { FactId = "rival", Object = "Anna Dell" }];
        Fact[] removed = mode == "one-removed" ? [one] : [one, two];
        Message[] recent = mode == "duplicate" ? [intro, first, last, last] : [intro, first, last];
        Message[] relevant = [mode == "conflicting-copy" ? last with { Content = "Another Nina West repairs pianos." } : last, first, intro];
        var reader = Substitute.For<IOwnedMessageReader>();
        reader.GetOwnedRecentAsync("owner", "session", 32, null, Arg.Any<CancellationToken>()).Returns(_ => mode switch
        {
            "other-parent" => Task.FromResult<IReadOnlyList<Message>>([first]),
            "late-edit" => Task.FromResult<IReadOnlyList<Message>>([first, last with { Content = "Another Nina West repairs pianos." }]),
            "reader-error" => Task.FromException<IReadOnlyList<Message>>(new InvalidOperationException()),
            _ => Task.FromResult<IReadOnlyList<Message>>(recent)
        });
        Task<(IReadOnlyList<Message> Recent, IReadOnlyList<Message> Relevant)> Act() =>
            MemoryContextAssembler.OmitActivityCopiesAsync(request, "owner", ranked, removed, recent, relevant,
                repo, reader, TimeProvider.System, mode == "expired" ? TimeSpan.Zero : null, new CancellationToken(mode == "cancelled"));
        if (mode == "cancelled")
        {
            Func<Task> act = Act;
            await act.Should().ThrowAsync<OperationCanceledException>();
            return;
        }
        var result = await Act();
        if (mode is not ("unverified" or "typed" or "complete-description" or "fronted" or "restrictive"))
        {
            result.Recent.Should().BeSameAs(recent);
            result.Relevant.Should().BeSameAs(relevant);
            return;
        }
        string excerpt = last.Content[..^" repairs flutes.".Length] + " […]";
        result.Recent.Select(m => m.Content).Should().Equal(intro.Content, "Nina West […]", excerpt);
        result.Relevant.Select(m => m.Content).Should().Equal(result.Recent.Reverse().Select(m => m.Content));
        result.Recent.Skip(1).Concat(result.Relevant.Take(2)).Should().OnlyContain(m => m.Embedding == null);
        recent[1].Content.Should().Be("Nina West repairs horns.");
        relevant[0].Content.Should().Be(last.Content);
    }
}
