// Copyright (c) 2026 PPN Corporation. All rights reserved.
// Licensed under the Apache License, Version 2.0.

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Zalo.Net.Contracts;

namespace Zalo.Net.WebSocket.Tests;

/// <summary>
/// Friend events in hand-built <c>601</c> frames, in the format public clients describe. All ids are invented.
/// </summary>
public sealed class FriendEventTests
{
    // More digits than a double can hold: one read through a double would come back changed.
    private const string Own = "9007199254740993";
    private const string Other = "9007199254740995";
    private const string Incoming = $$"""{"fromUid":"{{Other}}","toUid":"{{Own}}","src":30,"message":"Xin chào"}""";

    [Theory]
    [InlineData("req_v2", ZaloFriendEventKind.Requested)]
    [InlineData("undo_req", ZaloFriendEventKind.Withdrawn)]
    [InlineData("reject", ZaloFriendEventKind.Rejected)]
    public async Task RequestAct_FromTheOtherPerson_IsNotSelf(string act, ZaloFriendEventKind kind)
    {
        ZaloFriendEvent e = Assert.Single(await DispatchAsync(Control(act, Incoming)));

        Assert.Equal(new ZaloFriendEvent(kind, Other, Other, Own, IsSelf: false, Greeting: "Xin chào"), e);
    }

    [Theory]
    [InlineData("req_v2", ZaloFriendEventKind.Requested)]
    [InlineData("undo_req", ZaloFriendEventKind.Withdrawn)]
    [InlineData("reject", ZaloFriendEventKind.Rejected)]
    public async Task RequestAct_FromThisAccount_NamesTheOtherPerson(string act, ZaloFriendEventKind kind)
    {
        ZaloFriendEvent e = Assert.Single(await DispatchAsync(Control(act, $$"""{"fromUid":"{{Own}}","toUid":"{{Other}}"}""")));

        Assert.Equal(new ZaloFriendEvent(kind, Other, Own, Other, IsSelf: true), e);
    }

    [Theory]
    [InlineData("add", ZaloFriendEventKind.Added, $"\"{Other}\"")]
    [InlineData("add", ZaloFriendEventKind.Added, Other)]
    [InlineData("remove", ZaloFriendEventKind.Removed, $"\"{Other}\"")]
    [InlineData("remove", ZaloFriendEventKind.Removed, Other)]
    public async Task FriendshipAct_WithABareUid_KeepsEveryDigit_AndDoesNotSayWhoActed(string act, ZaloFriendEventKind kind, string data)
    {
        ZaloFriendEvent e = Assert.Single(await DispatchAsync(Control(act, data)));

        Assert.Equal(new ZaloFriendEvent(kind, Other), e);
        Assert.Null(e.IsSelf);
    }

    [Fact]
    public async Task Data_AsAJsonString_IsReadLikeAnObject()
    {
        List<ZaloFriendEvent> events = await DispatchAsync(
            Control("req_v2", JsonSerializer.Serialize(Incoming, ZaloJsonContext.Default.String)),
            Control("req_v2", Incoming));

        Assert.Equal(2, events.Count);
        Assert.Equal(events[1], events[0]);
    }

    [Fact]
    public async Task Data_WithNumericUids_KeepsEveryDigit()
    {
        ZaloFriendEvent e = Assert.Single(await DispatchAsync(Control("req_v2", $$"""{"fromUid":{{Other}},"toUid":{{Own}}}""")));

        Assert.Equal(new ZaloFriendEvent(ZaloFriendEventKind.Requested, Other, Other, Own, IsSelf: false), e);
    }

    [Fact]
    public async Task GreetingCutInsideAnEmoji_DoesNotLoseTheEvent()
    {
        // Half a surrogate pair is valid JSON, but no string can be read from it.
        string data = $$"""{"fromUid":"{{Other}}","toUid":"{{Own}}","message":"Hi \ud83d"}""";

        List<ZaloFriendEvent> events = await DispatchAsync(
            Control("req_v2", data),
            Control("req_v2", JsonSerializer.Serialize(data, ZaloJsonContext.Default.String)));

        ZaloFriendEvent expected = new(ZaloFriendEventKind.Requested, Other, Other, Own, IsSelf: false);
        Assert.Equal([expected, expected], events);
    }

    [Theory]
    [InlineData("req")]
    [InlineData("seen_fr_req")]
    [InlineData("block")]
    [InlineData("pin_create")]
    [InlineData("something_new")]
    public async Task OtherActs_RaiseNothing(string act) => Assert.Empty(await DispatchAsync(Control(act, Incoming)));

    [Fact]
    public async Task ControlOfAnotherType_RaisesNothing()
        => Assert.Empty(await DispatchAsync($$$"""{"content":{"act_type":"group","act":"add","data":"{{{Other}}}"}}"""));

    [Theory]
    [InlineData("null")]
    [InlineData("42")]
    [InlineData("\"text\"")]
    [InlineData("""{"content":"text"}""")]
    [InlineData("""{"content":{"act_type":"fr","act":"req_v2"}}""")]
    [InlineData("""{"content":{"act_type":"fr","act":"req_v2","data":"{broken"}}""")]
    [InlineData("""{"content":{"act_type":"fr","act":"add","data":""}}""")]
    [InlineData("""{"content":{"act_type":"fr","act":"add","data":[1]}}""")]
    [InlineData("""{"content":{"act_type":"fr","act":"add","data":1.5}}""")]
    [InlineData("""{"content":{"act_type":"fr","act":"add","data":0}}""")]
    [InlineData($$$"""{"content":{"act_type":"fr","act":"add","data":"{{{Own}}}"}}""")]
    [InlineData($$$$"""{"content":{"act_type":"fr","act":"req_v2","data":{"toUid":"{{{{Own}}}}"}}}""")]
    [InlineData("""{"content":{"act_type":"fr","act":"req_v2","data":{"fromUid":"111","toUid":"222"}}}""")]
    public async Task BrokenControl_IsSkipped_AndTheOthersAreStillRead(string broken)
    {
        List<ZaloFriendEvent> events = await DispatchAsync(Control("req_v2", Incoming), broken, Control("add", Other));

        Assert.Equal([ZaloFriendEventKind.Requested, ZaloFriendEventKind.Added], events.Select(e => e.Kind));
    }

    [Fact]
    public async Task IdAndTimeBesideTheContent_AreReported()
    {
        string content = $$"""{"act_type":"fr","act":"add","data":"{{Other}}"}""";
        List<ZaloFriendEvent> events = await DispatchAsync(
            $$"""{"controlId":77,"ts":"1700000000000","content":{{content}}}""",
            $$"""{"id":"78","ts":1700000000001,"content":{{content}}}""",
            $$"""{"ts":"yesterday","content":{{content}}}""",
            $$"""{"content":{{content}}}""");

        Assert.Equal(["77", "78", null, null], events.Select(e => e.ControlId));
        Assert.Equal([1700000000000, 1700000000001, null, null], events.Select(e => e.TimestampMs));
    }

    [Fact]
    public async Task ThrowingSubscriber_DoesNotStopTheOthers_AndDiagnosticsNameNobody()
    {
        List<string> diagnostics = [];
        using IDisposable subscription = ZaloDiagnosticsEvents.Source.Subscribe(new Recorder(diagnostics));
        int calls = 0;

        await DispatchToAsync(
            e =>
            {
                calls++;
                throw new InvalidOperationException($"{e.UserId} {e.Greeting}");
            },
            Control("req_v2", Incoming),
            Control("req_v2", $$"""{"fromUid":"{{Other}}","toUid":"111","message":"Xin chào"}"""),
            Control("add", JsonSerializer.Serialize($"{Other} Xin chào", ZaloJsonContext.Default.String)),
            Control("add", Other));

        Assert.Equal(2, calls);
        string[] errors;
        lock (diagnostics)
        {
            errors = [.. diagnostics];
        }
        Assert.True(errors.Length >= 4);
        Assert.All(errors, text =>
        {
            Assert.DoesNotContain(Other, text, StringComparison.Ordinal);
            Assert.DoesNotContain("Xin", text, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task WithoutACallback_FriendEventsAreIgnored()
    {
        List<string> diagnostics = [];
        using IDisposable subscription = ZaloDiagnosticsEvents.Source.Subscribe(new Recorder(diagnostics));

        await DispatchToAsync(null, Control("req_v2", Incoming));

        // Calling the missing callback would be caught and only leave this trace.
        lock (diagnostics)
        {
            Assert.DoesNotContain(diagnostics, text => text.Contains(nameof(NullReferenceException), StringComparison.Ordinal));
        }
    }

    [Fact]
    public void ClientWithoutFriendEvents_StillAcceptsASubscriber()
    {
        // The interface member has a default, so implementations written before it still compile and run.
        MethodInfo add = typeof(IZaloClient).GetEvent(nameof(IZaloClient.FriendEventReceived))!.AddMethod!;

        Assert.False(add.IsAbstract);
    }

    private static string Control(string act, string data)
        => $$$"""{"content":{"act_type":"fr","act":"{{{act}}}","data":{{{data}}}}}""";

    private static async Task<List<ZaloFriendEvent>> DispatchAsync(params string[] controls)
    {
        List<ZaloFriendEvent> events = [];
        await DispatchToAsync(events.Add, controls);
        return events;
    }

    [SuppressMessage("Trimming", "IL2075", Justification = "Reflection test helper")]
    private static async Task DispatchToAsync(Action<ZaloFriendEvent>? onFriendEvent, params string[] controls)
    {
        ZaloSession session = new(
            new ZaloSessionMaterial("[]", "", "imei", Own, "ua"), Own, ["wss://ws.zalo.me"], new Dictionary<string, string[]>(), 20_000);
        ZaloWsListener listener = new(session, _ => { }, _ => { }) { OnFriendEvent = onFriendEvent };

        string payload = $$$"""{"data":{"controls":[{{{string.Join(',', controls)}}}]}}""";
        byte[] body = Encoding.UTF8.GetBytes($$"""{"data":{{JsonSerializer.Serialize(payload, ZaloJsonContext.Default.String)}},"encrypt":0}""");
        byte[] frame = [0x01, 601 & 0xFF, 601 >> 8, 0, .. body];

        MethodInfo method = typeof(ZaloWsListener).GetMethod("DispatchFrameAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        object state = Activator.CreateInstance(typeof(ZaloWsListener).GetNestedType("CipherState", BindingFlags.NonPublic)!)!;
        await (Task)method.Invoke(listener, [frame, state, CancellationToken.None])!;
    }

    private sealed class Recorder(List<string> written) : IObserver<KeyValuePair<string, object?>>
    {
        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }

        // Tests of other classes write to the same source at the same time.
        public void OnNext(KeyValuePair<string, object?> value)
        {
            lock (written)
            {
                written.Add($"{value.Key} {value.Value}");
            }
        }
    }
}
