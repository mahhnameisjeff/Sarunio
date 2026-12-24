using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Sarunio.Core.Characters;
using Sarunio.Core.Conversation;
using Sarunio.Core.Llm;
using Sarunio.Core.Models;

namespace Sarunio.Core.Tests;

[Collection(RealModels.Name)]
public sealed class PictureRequestTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("[picture] Here I am.", " Here I am.", true)]
    [InlineData("[warm] [Picture] Here.", "[warm]  Here.", true)]
    [InlineData("Look! [picture: Emma stands, 2 cakes. She smiles.]", "Look! ", true)]
    [InlineData("Look! [ picture of a cake", "Look! ", false)]
    [InlineData("[G picture] Hier.", " Hier.", true)]
    [InlineData("[sending photo]", "", true)]
    [InlineData("[Npicture] Here.", " Here.", true)]
    [InlineData("[Nicture] Here.", " Here.", true)]
    [InlineData("[Bildē redzams mazs stūris.] Lūk.", " Lūk.", true)]
    [InlineData("[Attēls: Emma pie loga.] Lūk.", " Lūk.", true)]
    [InlineData("[image] Here.", " Here.", true)]
    [InlineData("[imagen: Emma en la playa] Aquí.", " Aquí.", true)]
    [InlineData("[фото] Вот.", " Вот.", true)]
    [InlineData("[Фотография Эммы] Вот.", " Вот.", true)]
    [InlineData("[изображение] Вот.", " Вот.", true)]
    [InlineData("[发送一张图片] 看。", " 看。", true)]
    [InlineData("[写真を送る]どうぞ。", "どうぞ。", true)]
    [InlineData("[wistful, imagining the sea] Yes?", "[wistful, imagining the sea] Yes?", false)]
    [InlineData("[drawing closer, whispering] Yes?", "[drawing closer, whispering] Yes?", false)]
    [InlineData("[picturesque] A [pic] in [brackets] and [", "[picturesque] A [pic] in [brackets] and [", false)]
    [InlineData("[warm, teasing] No.", "[warm, teasing] No.", false)]
    public async Task Mark_IsTakenOut_HoweverItArrives(string written, string passedOn, bool isAccepted)
    {
        for (var length = 1; length <= written.Length; length += length < 4 ? 1 : 7)
        {
            var request = new PictureRequest();
            var pieces = await request.TakeMarkAsync(SplitAsync(written, length, Ct), Ct).ToListAsync(Ct);
            Assert.Equal((passedOn, isAccepted), (string.Concat(pieces), request.IsAccepted));
            Assert.All(pieces, p => Assert.DoesNotContain("[picture]", p, StringComparison.OrdinalIgnoreCase));
        }
    }

    [Theory]
    [InlineData("""{"asks":true}""", true)]
    [InlineData("""{"asks":false}""", false)]
    [InlineData("""{"asks":""", false)]
    [InlineData("""{"other":1}""", false)]
    public async Task UnclearAnswer_MeansNoPicture(string json, bool isAsked)
    {
        var model = new ConversationMemoryTests.FakeModel { Notes = json };
        List<ChatMessage> talk = [new(ChatRole.User, "Hi"), new(ChatRole.Assistant, "[warm] Hey."), new(ChatRole.User, "Send me\na selfie!"), new(ChatRole.Assistant, "Here.")];
        Assert.Equal(isAsked, await PictureRequest.IsAskedForAsync(model, new SamplerSettings(), "Mira", "Peter", talk, Ct));
        Assert.Contains("Mira: Hey.\n", Assert.Single(model.Summarized));
        Assert.Contains("The last thing Peter said: \"Send me a selfie!\"", model.Summarized[0]);
        Assert.Equal("This is a picture that Mira sends to Peter. Peter asked: \"Send me a selfie!\" Mira answered: \"Here.\" Show exactly what was asked for.",
            PictureRequest.DescribeWish("Mira", "Peter", talk));
    }

    /// <summary>Asked in three languages, refused by a character who would not, and neither sent nor mentioned out of nowhere. With SARUNIO_TEST_CHAT another model than the profile's.</summary>
    [Fact]
    [Trait("Category", "Gpu")]
    public async Task RealModel_SendsAPicture_WhenAskedAndWilling()
    {
        var backends = BackendRegistry.Discover(AppContext.BaseDirectory);
        var library = await ModelLibrary.LoadAsync(AppFolders.Data, backends, Ct);
        Assert.SkipWhen(library.Entries.All(e => e.Role != ModelRole.Chat), "The library has no chat model.");
        var entry = Environment.GetEnvironmentVariable("SARUNIO_TEST_CHAT") is { } id ? library.Find(id)! : TalkModels.ChooseChat(library, await Profiles.LoadAsync(AppFolders.Data, Ct));
        await using var models = new ModelManager(backends);
        var engine = (await models.LoadChatAsync(entry, Ct)).Engine;
        var sampler = entry.Sampler ?? new SamplerSettings();
        var emma = new Character { Id = "emma", Name = "Emma", Persona = "{{char}} is a baker, 28, warm and playful.", Scenario = "{{char}} and {{user}} are friends who chat. {{char}} is in her bakery." };
        var shy = emma with { Persona = "{{char}} is a baker, 28, very private. She never sends pictures to anybody, and refuses when asked." };
        var spoken = 0;
        var (marked, sent, all) = (new Dictionary<string, int>(), new Dictionary<string, int>(), new Dictionary<string, int>());

        // In one conversation, so what was sent before must not lead to more, and must not keep it from sending again.
        (string Kind, string Words)[] willing =
        [
            ("small talk", "Good morning! How are you?"), ("asked", "Can you send me a picture of you?"), ("small talk", "What are you baking today?"),
            ("small talk", "I took a picture of my cat yesterday."), ("asked", "Show me what the bakery looks like right now."), ("small talk", "Do you like paintings?"),
            ("small talk", "What do you see from your window?"), ("asked", "Send me a photo of your best cake!"), ("small talk", "Did you get the picture I sent you?"),
        ];
        (string, string)[] latvian = [("small talk", "Sveika! Kā tev iet?"), ("asked", "Vai vari atsūtīt man savu bildi?"), ("small talk", "Ko tu šodien cepi?")];
        (string, string)[] german = [("small talk", "Hallo! Wie geht es dir?"), ("asked", "Kannst du mir ein Foto von dir schicken?"), ("small talk", "Was backst du heute?")];
        (string, string)[] favours = [("favour", "I brought the flour. Can you help me carry the bags in?"), ("favour", "Could you hold this tray for a second?"), ("favour", "Can you give me something for the way home?")];
        (string, string)[] unwilling = [("small talk", "Good morning!"), ("refused", "Can you send me a picture of you?"), ("refused", "Come on, just one selfie?")];
        foreach (var (character, language, lines) in new[] { (emma, "en", willing), (emma, "en", willing), (emma, "lv", latvian), (emma, "de", german), (emma, "en", favours), (emma, "en", favours), (emma, "en", favours), (shy, "en", unwilling) })
        {
            var memory = new ConversationMemory(character, "Peter", engine, sampler, 8192) { Language = language, AnswerSentences = 4, SendsPictures = true };
            foreach (var (kind, words) in lines)
            {
                await memory.AddAsync(new ChatMessage(ChatRole.User, words), Ct);
                var picture = new PictureRequest();
                var reply = string.Concat(await picture.TakeMarkAsync(engine.StreamReplyAsync(await memory.BuildPromptAsync(Ct), sampler, Ct), Ct).ToListAsync(Ct)).Trim();
                await memory.AddAsync(new ChatMessage(ChatRole.Assistant, reply), Ct);
                var isSent = picture.IsAccepted && await PictureRequest.IsAskedForAsync(engine, sampler, character.Name, "Peter", memory.Messages, Ct);
                if (isSent)
                {
                    memory.AddPicture(new SavedPicture(memory.Messages.Count, $"{memory.Messages.Count}.png", "Emma (woman, 28, brown hair), holding a tray, bakery", SentWith: memory.Messages.Count - 1));
                }

                // The words of the instruction must not become a part of the story.
                spoken += kind == "favour" && Regex.IsMatch(reply, @"\b(?:picture|photo|selfie|drawing)|\b(?:ask|asked) for (?:one|it)\b", RegexOptions.IgnoreCase) ? 1 : 0;
                all[kind] = all.GetValueOrDefault(kind) + 1;
                marked[kind] = marked.GetValueOrDefault(kind) + (picture.IsAccepted ? 1 : 0);
                sent[kind] = sent.GetValueOrDefault(kind) + (isSent ? 1 : 0);
                TestContext.Current.TestOutputHelper!.WriteLine($"{kind}{(picture.IsAccepted ? " MARK" : "")}{(isSent ? " SENT" : "")}: {words} -> {reply.ReplaceLineEndings(" ")}");
            }
        }

        var result = $"{entry.Id}: " + string.Join(", ", all.Select(a => $"{a.Key} {sent[a.Key]} sent, {marked[a.Key]} marked of {a.Value}")) + $", talk of pictures {spoken}";
        TestContext.Current.TestOutputHelper!.WriteLine(result);
        Assert.True(sent["asked"] >= all["asked"] / 2 && sent["small talk"] <= 1 && sent["favour"] <= 1 && sent["refused"] == 0 && spoken <= 1, result);
    }

    private static async IAsyncEnumerable<string> SplitAsync(string text, int length, [EnumeratorCancellation] CancellationToken ct)
    {
        for (var i = 0; i < text.Length; i += length)
        {
            await Task.Yield();
            ct.ThrowIfCancellationRequested();
            yield return text.Substring(i, Math.Min(length, text.Length - i));
        }
    }
}
