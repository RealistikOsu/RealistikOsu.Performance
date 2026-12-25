using NUnit.Framework;
using RealistikOsu.Performance.Data;

namespace RealistikOsu.Performance.Tests.Data
{
    [TestFixture]
    public class ModComboTest
    {
        [TestCase(0, "[]")]
        [TestCase(8 | 64 | 128, "[{\"acronym\": \"RX\"}, {\"acronym\": \"DT\"}, {\"acronym\": \"HD\"}]")]
        [TestCase(8 | 64 | 512, "[{\"acronym\": \"HD\"}, {\"acronym\": \"DT\"}]")]
        [TestCase(8 | 64, "[{\"acronym\": \"NC\", \"settings\": {\"speed_change\": 1.15}}, {\"acronym\": \"HD\"}]")]
        [TestCase(256, "[{\"acronym\": \"DC\"}]")]
        [TestCase(16 | 32 | 16384, "[{\"acronym\": \"HR\"}, {\"acronym\": \"CL\"}, {\"acronym\": \"MU\"}]")]
        [TestCase(1 << 23, "[{\"acronym\": \"DA\", \"settings\": {\"approach_rate\": 10}}]")]
        public void TestTheSameComboOnBothClients(int bits, string list)
        {
            Assert.That(ModCombo.OfBits(bits), Is.EqualTo(ModCombo.OfList(list)));
        }

        [Test]
        public void TestDifferentModsAreDifferentCombos()
        {
            Assert.That(ModCombo.OfBits(8 | 64), Is.Not.EqualTo(ModCombo.OfBits(8 | 16 | 64)));
            Assert.That(ModCombo.OfBits(0), Is.Not.EqualTo(ModCombo.OfList("[{\"acronym\": \"TC\"}]")));
        }
    }
}
