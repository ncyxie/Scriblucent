using System.Text.Json;
using Scriblucent.AI.Protocol;

namespace Scriblucent.Tests;

public sealed class WorkerProtocolTests
{
    [Fact]
    public void Requests_come_out_as_they_went_in()
    {
        var generate = new WorkerGenerateRequest
        {
            RequestId = "7", Prompt = "Užrašas\nsu eilutėmis", Stops = ["<|im_end|>"], Grammar = "root ::= \"Q: \"", Seed = 121,
            MaxTokens = 3000, Temperature = .4f, TopP = .5f, TopK = 40, Letters = true
        };
        var back = Assert.IsType<WorkerGenerateRequest>(WorkerWire.DeserializeRequest(WorkerWire.SerializeRequest(generate)));
        IReadOnlyList<string> none = [];
        Assert.Equal(generate with { Stops = none }, back with { Stops = none });
        Assert.Equal(generate.Stops, back.Stops);
        Assert.Equal(new WorkerStartRequest { ModelPath = "C:/models/a.gguf", ContextSize = 8192, Card = "Radeon" },
            WorkerWire.DeserializeRequest(WorkerWire.SerializeRequest(new WorkerStartRequest { ModelPath = "C:/models/a.gguf", ContextSize = 8192, Card = "Radeon" })));
        Assert.Equal(new WorkerCancelRequest { RequestId = "7" }, WorkerWire.DeserializeRequest(WorkerWire.SerializeRequest(new WorkerCancelRequest { RequestId = "7" })));
    }

    [Fact]
    public void Answers_come_out_as_they_went_in()
    {
        var complete = Assert.IsType<WorkerGenerateCompleteResponse>(WorkerWire.DeserializeResponse(WorkerWire.SerializeResponse(
            new WorkerGenerateCompleteResponse { RequestId = "7", Cut = true, Picks = [[.9f, .1f], [.2f, .8f]] })));
        Assert.True(complete.Cut);
        Assert.Equal("7", complete.RequestId);
        Assert.Equal([.2f, .8f], complete.Picks[1]);
        foreach (var answer in new WorkerResponse[]
        {
            new WorkerStartedResponse { Card = "Radeon" }, new WorkerTokenResponse { RequestId = "7", Text = "ė\n" },
            new WorkerErrorResponse { RequestId = "7", Message = "Too long", TooLong = true }
        })
            Assert.Equal(answer, WorkerWire.DeserializeResponse(WorkerWire.SerializeResponse(answer)));
    }

    [Fact]
    public void Cards_of_one_kind_are_told_apart() =>
        Assert.Equal(["Twin (1)", "Other", "Twin (2)"], CardNames.Of(["Twin", "Other", "Twin"]));

    [Theory]
    [InlineData("start")]
    [InlineData("generate")]
    [InlineData("cancel")]
    public void A_message_is_one_line_that_says_what_it_is(string type)
    {
        WorkerRequest request = type switch { "start" => new WorkerStartRequest(), "generate" => new WorkerGenerateRequest { Prompt = "a\nb" }, _ => new WorkerCancelRequest() };
        var line = WorkerWire.SerializeRequest(request);
        Assert.DoesNotContain('\n', line);
        Assert.Equal(type, JsonDocument.Parse(line).RootElement.GetProperty("type").GetString());
    }
}
