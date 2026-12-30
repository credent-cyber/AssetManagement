using AssetManagement.Server.Service.Integration;
using Xunit;

namespace AssetManagement.Tests
{
    /// <summary>
    /// The one fiddly bit of the WhatsApp path: turning a stored mobile number into a gateway chat
    /// id. A wrong country code or a stray '+' would silently misroute every message.
    /// </summary>
    public class WhatsAppNumberTests
    {
        [Fact]
        public void A_bare_ten_digit_number_gets_the_country_code_prepended()
        {
            Assert.Equal("919625743774@c.us", WahaWhatsAppSender.ToChatId("9625743774", "91"));
        }

        [Fact]
        public void A_number_already_carrying_a_country_code_is_left_alone()
        {
            Assert.Equal("919625743774@c.us", WahaWhatsAppSender.ToChatId("919625743774", "91"));
        }

        [Fact]
        public void Punctuation_and_spaces_are_stripped_to_digits()
        {
            Assert.Equal("919625743774@c.us", WahaWhatsAppSender.ToChatId("+91 96257 43774", "91"));
        }

        [Fact]
        public void A_too_short_number_is_rejected()
        {
            Assert.Null(WahaWhatsAppSender.ToChatId("12345", "91"));
        }

        [Fact]
        public void Empty_or_null_is_rejected()
        {
            Assert.Null(WahaWhatsAppSender.ToChatId("", "91"));
            Assert.Null(WahaWhatsAppSender.ToChatId(null, "91"));
        }
    }
}
