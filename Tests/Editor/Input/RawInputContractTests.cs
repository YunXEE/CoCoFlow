using CoCoFlow.Runtime.Input.Contracts;
using NUnit.Framework;

// 检查输入名称、采样顺序和重复动作的查找结果。
namespace CoCoFlow.Tests.Editor.Input
{
    public sealed class RawInputContractTests
    {
        #region Public API

        [Test]
        public void FullNamesRemainDistinctEvenWhenLegacyKeysCollide()
        {
            var prefix = new string('a', 64);
            string[] names = { "中", "-", prefix + "甲", prefix + "乙", null, "", "Move", "move" };
            var records = new RawInputRecord[names.Length];
            for (int i = 0; i < names.Length; i++) records[i] = Record(names[i], RawInputPhase.Held, (ulong)i);
            var input = new InputIntentContract("游戏=开始", records);
            Assert.AreEqual("游戏=开始", input.ActiveMap);
            for (int i = 0; i < names.Length; i++)
            {
                Assert.IsTrue(input.TryFind(names[i], RawInputPhase.Held, out var hit));
                Assert.AreEqual(i, hit.Sequence);
                Assert.AreEqual(names[i], hit.Action);
            }
        }

        [Test]
        public void Intent_TryGetReadsChangesThenCurrentBeyondEightRecords()
        {
            Assert.IsFalse(default(InputIntentContract).TryGet(0, out _));
            var changes = new RawInputRecord[10];
            for (int index = 0; index < changes.Length; index++)
            {
                changes[index] = Record("Jump", RawInputPhase.Performed, (ulong)(index + 1));
            }

            var intent = new InputIntentContract(default, changes, new[] { Record("Move", RawInputPhase.Held) });
            Assert.AreEqual(11, intent.Count);
            Assert.IsTrue(intent.TryGet(9, out RawInputRecord lastChange));
            Assert.AreEqual(10UL, lastChange.Sequence);
            Assert.IsTrue(intent.TryGet(10, out RawInputRecord current));
            Assert.AreEqual("Move", current.Action);
            Assert.IsFalse(intent.TryGet(-1, out _));
            Assert.IsFalse(intent.TryGet(11, out _));
        }

        [Test]
        public void Intent_TryFindMatchesPhaseAndReturnsFirstDuplicate()
        {
            var intent = new InputIntentContract(default, new[]
            {
                Record("Jump", RawInputPhase.Started, 1),
                Record("Jump", RawInputPhase.Performed, 2),
                Record("Jump", RawInputPhase.Performed, 3)
            }, new[] { Record("Move", RawInputPhase.Held) });

            Assert.IsTrue(intent.TryFind("Jump", RawInputPhase.Performed, out RawInputRecord record));
            Assert.AreEqual(2UL, record.Sequence);
            Assert.IsFalse(intent.TryFind("Jump", RawInputPhase.Canceled, out _));
            Assert.IsTrue(intent.TryFind("Move", RawInputPhase.Held, out _));
        }

        #endregion

        #region Internal Logic

        private static RawInputRecord Record(string action, RawInputPhase phase, ulong sequence = 0) =>
            new RawInputRecord
            {
                Action = action,
                Phase = phase,
                Sequence = sequence
            };

        #endregion
    }
}
