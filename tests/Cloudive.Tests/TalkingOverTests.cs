using Cloudive.Voice;

namespace Cloudive.Tests;

/// <summary>Interrupting Cloudive by talking, while the microphone hears Cloudive too.</summary>
public class TalkingOverTests
{
    private const string Answer = "The weather in Paris is sunny today, with a high of twenty-two degrees. It'll stay dry until Thursday, when some rain is expected in the evening.";

    [Theory]
    [InlineData("the")]
    [InlineData("the weather in paris is")]
    [InlineData("the weather in Paris is sun")]
    [InlineData("the whether in Paris is sunny today")]
    [InlineData("the weather in pairs is sunny today with a high of 22 degrees")]
    [InlineData("with a high of 22° it'll stay dry until Thursday when")]
    [InlineData("rain is expected in the evening")]
    [InlineData("the weather in Paris is sunny two day")]
    [InlineData("it'll stay dry on till Thursday when some rain")]
    [InlineData("hm")]
    [InlineData("")]
    public void Its_own_voice_does_not_interrupt_it(string heard) => Assert.False(TalkingOver.IsPerson(heard, Answer));

    [Theory]
    [InlineData("what about London")]
    [InlineData("hold on")]
    [InlineData("stop")]
    [InlineData("Wait")]
    [InlineData("what's the weather like tomorrow")]
    [InlineData("the weather in Paris is sunny today what about London")]
    [InlineData("the weather in Paris is sunny today with a stop")]
    [InlineData("it'll stay dry until no I meant Rome")]
    [InlineData("the weather in Paris is sunny what about the moon")]
    [InlineData("the high of twenty-two degrees what about the evening tomorrow")]
    [InlineData("what's the weather in Paris tomorrow")]
    [InlineData("明日の天気は")]
    public void Somebody_talking_interrupts_it(string heard) => Assert.True(TalkingOver.IsPerson(heard, Answer));

    [Fact]
    public void A_word_it_is_about_to_say_is_not_taken_for_a_command() => Assert.False(TalkingOver.IsPerson("stop", "Stop the car before you call."));

    [Theory]
    [InlineData("the weather in Paris is sunny today what about London", "what about London")]
    [InlineData("the whether in Paris is sunny today, what about London?", "what about London?")]
    [InlineData("the weather in Paris is sunny today with a stop", "stop")]
    [InlineData("the weather in Paris is sunny what about the moon", "what about the moon")]
    [InlineData("what about London", "what about London")]
    [InlineData("the weather in Rome", "the weather in Rome")]
    [InlineData("what's the weather in Paris tomorrow", "what's the weather in Paris tomorrow")]
    [InlineData("the weather in Paris is", "")]
    [InlineData("the", "")]
    public void Only_what_the_person_said_is_sent(string heard, string theirs) => Assert.Equal(theirs, TalkingOver.Without(heard, Answer));
}
