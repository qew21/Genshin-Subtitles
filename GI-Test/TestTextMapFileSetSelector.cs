using System;
using System.Linq;
using GI_Subtitles.Common;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace GI_Test
{
    [TestClass]
    public class TestTextMapFileSetSelector
    {
        private sealed class Candidate
        {
            public Candidate(string name, int? partIndex)
            {
                Name = name;
                PartIndex = partIndex;
            }

            public string Name { get; }
            public int? PartIndex { get; }
        }

        [TestMethod]
        public void SingleFile_IsSelectedUnchanged()
        {
            var single = new Candidate("single", null);

            var selected = TextMapFileSetSelector.SelectCompleteFileSet(
                new[] { single }, candidate => candidate.PartIndex, "TextMap", "EN");

            Assert.AreEqual(1, selected.Count);
            Assert.AreSame(single, selected[0]);
        }

        [TestMethod]
        public void NumberedParts_AreOrderedAndTakePrecedenceOverStaleSingleFile()
        {
            var selected = TextMapFileSetSelector.SelectCompleteFileSet(
                new[]
                {
                    new Candidate("old-single", null),
                    new Candidate("part-1", 1),
                    new Candidate("part-0", 0)
                },
                candidate => candidate.PartIndex,
                "TextMap",
                "RU");

            CollectionAssert.AreEqual(new[] { "part-0", "part-1" },
                selected.Select(candidate => candidate.Name).ToArray());
        }

        [TestMethod]
        public void MissingOrDuplicatePart_IsRejected()
        {
            Assert.ThrowsExactly<InvalidOperationException>(() =>
                TextMapFileSetSelector.SelectCompleteFileSet(
                    new[] { new Candidate("part-0", 0), new Candidate("part-2", 2) },
                    candidate => candidate.PartIndex,
                    "TextMap",
                    "TH"));
            Assert.ThrowsExactly<InvalidOperationException>(() =>
                TextMapFileSetSelector.SelectCompleteFileSet(
                    new[] { new Candidate("part-a", 0), new Candidate("part-b", 0) },
                    candidate => candidate.PartIndex,
                    "TextMap",
                    "TH"));
        }

        [TestMethod]
        public void MissingOptionalLayer_ReturnsAnExplicitEmptySet()
        {
            var selected = TextMapFileSetSelector.SelectCompleteFileSet(
                Array.Empty<Candidate>(),
                candidate => candidate.PartIndex,
                "overwrite TextMap",
                "EN",
                required: false);

            Assert.AreEqual(0, selected.Count);
        }
    }
}
