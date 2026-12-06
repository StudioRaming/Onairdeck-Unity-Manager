using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace OnAirDeck.UnityManager.EditModeTests
{
    /// <summary>
    /// Click work queued with ManagerWindow.Defer runs after the OnGUI pass that queued it, from the editor's delayCall, so a modal
    /// dialog or a view change never happens inside a draw. Needs the ATELIER_DEV_SERVER define like the other window tests: the
    /// window must not reach the real server while it is open.
    /// </summary>
    public class ManagerWindowDeferTests
    {
        private string _oldFunctionsUrl;
        private ManagerWindow _window;

        [SetUp]
        public void SetUp()
        {
#if !ATELIER_DEV_SERVER
            Assert.Ignore("Needs the ATELIER_DEV_SERVER define (Assets/csc.rsp: -define:ATELIER_DEV_SERVER).");
#endif
            ImportRequestWatcher.Paused = true;
            _oldFunctionsUrl = EditorPrefs.GetString(DevServer.FunctionsUrlPref, "");
            // Nothing listens here: the window stays signed out and sends nothing real.
            EditorPrefs.SetString(DevServer.FunctionsUrlPref, "http://127.0.0.1:1/");
            Assert.IsTrue(DevServer.Redirected, "the dev server override is not active");
            _window = EditorWindow.GetWindow<ManagerWindow>();
            _window.Show();
        }

        [TearDown]
        public void TearDown()
        {
            if (_window != null) _window.Close();
            EditorPrefs.SetString(DevServer.FunctionsUrlPref, _oldFunctionsUrl ?? "");
        }

        private void Defer(Action action)
        {
            var method = typeof(ManagerWindow).GetMethod("Defer", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(method, "ManagerWindow.Defer was renamed: update this test");
            method.Invoke(_window, new object[] { action });
        }

        // Real time, not frames: a window the editor does not paint (minimized, behind another one) may take a while to get its OnGUI.
        private static IEnumerator WaitUntil(Func<bool> done, double seconds)
        {
            var end = EditorApplication.timeSinceStartup + seconds;
            while (!done() && EditorApplication.timeSinceStartup < end) yield return null;
        }

        [UnityTest]
        public IEnumerator DeferredActionRunsOutsideOnGUI()
        {
            var ran = false;
            var insideGui = false;
            Defer(() => { ran = true; insideGui = Event.current != null; });
            Assert.IsFalse(ran, "an action must not run inside Defer itself");
            yield return WaitUntil(() => ran, 10);
            Assert.IsTrue(ran, "the deferred action never ran");
            Assert.IsFalse(insideGui, "the action ran while an OnGUI event was active (Event.current was set)");
        }

        [UnityTest]
        public IEnumerator ExitGuiExceptionDoesNotDropTheRestOfTheQueue()
        {
            var second = false;
            Defer(() => { throw new ExitGUIException(); });
            Defer(() => { second = true; });
            yield return WaitUntil(() => second, 10);
            Assert.IsTrue(second, "an ExitGUIException in one action dropped the actions queued after it");
        }

        [UnityTest]
        public IEnumerator AnActionMayQueueAnotherAndTheOrderIsKept()
        {
            var order = new List<string>();
            Defer(() => { order.Add("a"); Defer(() => order.Add("c")); });
            Defer(() => order.Add("b"));
            yield return WaitUntil(() => order.Count == 3, 10);
            CollectionAssert.AreEqual(new[] { "a", "b", "c" }, order);
        }

        // A stand-in for a dialog: a real modal editor window (nested event loop) that closes itself after a few of its own paints.
        // The nested loop does not run EditorApplication.update, so the window ends itself from OnGUI.
        private sealed class ModalProbe : EditorWindow
        {
            private int _paints;

            private void OnGUI()
            {
                GUILayout.Label("modal probe");
                if (++_paints > 5) { Close(); GUIUtility.ExitGUI(); }
                Repaint();
            }
        }

        [UnityTest]
        public IEnumerator AModalOpenedByAnActionRaisesNoGuiError()
        {
            var errors = new List<string>();
            Application.LogCallback capture = (message, stack, type) =>
            {
                if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert) errors.Add(message);
            };
            var ignore = LogAssert.ignoreFailingMessages;
            LogAssert.ignoreFailingMessages = true;
            Application.logMessageReceived += capture;
            var shown = 0;
            try
            {
                Defer(() =>
                {
                    var probe = ScriptableObject.CreateInstance<ModalProbe>();
                    probe.ShowModal();
                    shown++;
                });
                yield return WaitUntil(() => shown > 0, 10);
                // A few more paints of the Manager window after the modal closed.
                yield return WaitUntil(() => false, 1.0);
            }
            finally
            {
                Application.logMessageReceived -= capture;
                LogAssert.ignoreFailingMessages = ignore;
            }
            Assert.AreEqual(1, shown, "the modal did not open exactly once");
            Assert.AreEqual(0, errors.Count, "GUI errors while a modal opened from a deferred action: " + string.Join(" | ", errors));
        }

        [UnityTest]
        public IEnumerator ClosingTheWindowDropsPendingActions()
        {
            var ran = false;
            Defer(() => { ran = true; });
            _window.Close();
            _window = null;
            yield return WaitUntil(() => false, 1.0);
            Assert.IsFalse(ran, "an action queued before the window closed still ran");
        }
    }
}
