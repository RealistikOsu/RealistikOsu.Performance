using Newtonsoft.Json;
using NUnit.Framework;
using RealistikOsu.Performance.Queue;

namespace RealistikOsu.Performance.Tests.Queue
{
    [TestFixture]
    public class ScoreItemTest
    {
        [Test]
        public void TestReadsWhatOtherServicesPush()
        {
            var item = JsonConvert.DeserializeObject<ScoreItem>("{\"table\":\"scores_relax\",\"score_id\":123}")!;

            Assert.That(item.Table, Is.EqualTo("scores_relax"));
            Assert.That(item.ScoreId, Is.EqualTo(123));
            Assert.That(item.IsLazer, Is.False);
            Assert.That(item.Recalc, Is.False);
        }

        [Test]
        public void TestReadsAOverallRebuild()
        {
            var item = JsonConvert.DeserializeObject<ScoreItem>("{\"table\":\"overall\",\"user_id\":1000}")!;

            Assert.That(item.IsOverall, Is.True);
            Assert.That(item.UserId, Is.EqualTo(1000));
        }

        [Test]
        public void TestSurvivesBeingRequeued()
        {
            var item = JsonConvert.DeserializeObject<ScoreItem>(JsonConvert.SerializeObject(new ScoreItem("lazer_scores", 9) { TotalRetries = 2, Recalc = true }))!;

            Assert.That(item.IsLazer, Is.True);
            Assert.That(item.ScoreId, Is.EqualTo(9));
            Assert.That(item.TotalRetries, Is.EqualTo(2));
            Assert.That(item.Recalc, Is.True);
        }
    }
}
