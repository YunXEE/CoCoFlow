#define COCOFLOW_LOG

using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using CoCoFlow.Runtime.Core;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace CoCoFlow.Tests.Runtime.Core
{
    public sealed class CoCoRuntimeConsumerTests
    {
        #region Public API

        [Test]
        public void InterfaceWaitsRunOnceAndUnregisterOnlyRemovesTheCurrentInstance()
        {
            IScore first = new Score(), second = new Score();
            var queued = new List<IScore>();
            var immediate = new List<IScore>();
            Assert.That(CoCoServices.Get<IScore>(), Is.Null);
            Assert.That(CoCoServices.TryGet<IScore>(out var missing), Is.False);
            Assert.That(missing, Is.Null);
            using var waiting = CoCoServices.WaitFor<IScore>(queued.Add);
            Assert.That(queued, Is.Empty);
            try
            {
                CoCoServices.Register(first);
                Assert.That(queued, Is.EqualTo(new[] { first }));
                Assert.That(CoCoServices.Get<Score>(), Is.Null);
                using var ready = CoCoServices.WaitFor<IScore>(immediate.Add);
                Assert.That(immediate, Is.EqualTo(new[] { first }));

                LogAssert.Expect(LogType.Warning, new Regex(nameof(IScore)));
                CoCoServices.Register(second);
                CoCoServices.Unregister(first);
                Assert.That(CoCoServices.TryGet<IScore>(out var current), Is.True);
                Assert.That(current, Is.SameAs(second));
                Assert.That(CoCoServices.Get<IScore>(), Is.SameAs(second));
                Assert.That(queued, Is.EqualTo(new[] { first }));
                Assert.That(immediate, Is.EqualTo(new[] { first }));
                CoCoServices.Unregister(second);
                Assert.That(CoCoServices.Get<IScore>(), Is.Null);
            }
            finally
            {
                CoCoServices.Unregister(first);
                CoCoServices.Unregister(second);
            }
        }

        [Test]
        public void ClearAllDropsRegistrationsAndPendingWaitsAcrossSessions()
        {
            int calls = 0;
            var score = new Score();
            using var waiting = CoCoServices.WaitFor<Score>(_ => calls++);
            try
            {
                CoCoServices.Register<IScore>(score);
                Assert.That(CoCoServices.Get<IScore>(), Is.SameAs(score));
                CoCoServices.ClearAll();
                Assert.That(CoCoServices.Get<IScore>(), Is.Null);
                CoCoServices.Register(score);
                Assert.That(CoCoServices.Get<Score>(), Is.SameAs(score));
                Assert.That(calls, Is.Zero);
            }
            finally
            {
                CoCoServices.Unregister<IScore>(score);
                CoCoServices.Unregister(score);
            }
        }

        [Test]
        public void DiagnosticsStaySilentAndOnlyExplicitLogsReachTheActiveSubscriber()
        {
            string marker = Guid.NewGuid().ToString("N");
            int builds = 0;
            var events = new List<CoCoLogEvent>();
            var console = new List<LogType>();
            var agent = new CoCoEventAgent();
            agent.Subscribe((in CoCoLogEvent entry) => events.Add(entry));
            void OnConsole(string message, string stack, LogType type) => console.Add(type);

            Application.logMessageReceived += OnConsole;
            try
            {
                const CoCoDiagnosticDomain domain = CoCoDiagnosticDomain.Pooling;
                Assert.That(CoCoDiagnostic.None.IsNone, Is.True);
                CoCoDiagnostic.Info(domain, CoCoDiagnosticCode.PoolScopeClosing, marker);
                CoCoDiagnostic.Warning(domain, CoCoDiagnosticCode.PooledHandleAlreadyReturned, marker);
                CoCoDiagnostic.Error(domain, CoCoDiagnosticCode.PoolNotReady, marker);
                Assert.That(events, Is.Empty);
                Assert.That(console, Is.Empty);

                LogAssert.Expect(LogType.Warning, new Regex(marker + " warning$"));
                LogAssert.Expect(LogType.Error, new Regex(marker + " error$"));
                DateTime before = DateTime.Now;
                CoCoLog.Log(marker + " ordinary " + ++builds);
                CoCoLog.Warning(marker + " warning");
                CoCoLog.Error(marker + " error");
                agent.UnsubscribeAll();
                CoCoLog.Log(marker + " after");

                Assert.That(builds, Is.EqualTo(1));
                Assert.That(console, Is.EqualTo(new[] { LogType.Warning, LogType.Error }));
                Assert.That(events.ConvertAll(e => e.Level),
                    Is.EqualTo(new[] { CoCoLogLevel.Log, CoCoLogLevel.Warning, CoCoLogLevel.Error }));
                Assert.That(events.ConvertAll(e => e.Message),
                    Is.EqualTo(new[] { marker + " ordinary 1", marker + " warning", marker + " error" }));
                foreach (var entry in events)
                {
                    Assert.That(entry.ModuleName, Is.EqualTo("Runtime"));
                    Assert.That(entry.ClassName, Is.EqualTo(nameof(CoCoRuntimeConsumerTests)));
                    Assert.That(entry.Timestamp, Is.InRange(before, DateTime.Now));
                }
            }
            finally
            {
                Application.logMessageReceived -= OnConsole;
                agent.UnsubscribeAll();
            }
        }

        #endregion

        #region Internal Logic
        private interface IScore { }
        private sealed class Score : IScore { }
        #endregion
    }
}
