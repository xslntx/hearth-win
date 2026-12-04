using System;
using System.Collections;
using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using Hearth.Calls;
using Hearth.E2ee;
using Hearth.Legacy;
using Hearth.UI;

namespace Hearth.App
{
    /// <summary>Offline lifecycle checks: no microphone, speakers, desktop capture or server.</summary>
    public static class CallResourceSelfTest
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

        public static void Run(Checks c)
        {
            c.Section("Call resources after leave and camera changes (offline)");
            MethodInfo store = typeof(CallEngine).GetMethod("StoreFrame", Private);
            MethodInfo drop = typeof(CallEngine).GetMethod("DropFrame", Private);
            IntPtr pixels = Marshal.AllocHGlobal(64 * 48 * 4);
            bool releasePixels = true;
            Marshal.Copy(new byte[64 * 48 * 4], 0, pixels, 64 * 48 * 4);
            try
            {
                CallEngine engine = new CallEngine();
                store.Invoke(engine, new object[] { "peer|cam", pixels, 64, 48, 64 * 4 });
                c.Ok("a received picture is available before leaving", engine.HasFrame("peer", false));
                engine.Leave();
                c.Ok("leaving releases received video instead of retaining it", !engine.HasFrame("peer", false));
                store.Invoke(engine, new object[] { "peer|cam", pixels, 64, 48, 64 * 4 });
                c.Ok("a late capture callback cannot recreate video after leaving", !engine.HasFrame("peer", false));

                CallEngine busy = new CallEngine();
                store.Invoke(busy, new object[] { "peer|cam", pixels, 64, 48, 64 * 4 });
                object engineGate = typeof(CallEngine).GetField("gate", Private).GetValue(busy);
                Exception failure = null;
                using (Bitmap target = new Bitmap(64, 48))
                using (Graphics graphics = Graphics.FromImage(target))
                {
                    Thread draw = new Thread(new ThreadStart(delegate
                    {
                        try { for (int i = 0; i < 1000; i++) busy.DrawVideo(graphics, "peer", false, new Rectangle(0, 0, 64, 48)); }
                        catch (Exception ex) { failure = ex; }
                    }));
                    Thread changes = new Thread(new ThreadStart(delegate
                    {
                        try
                        {
                            for (int i = 0; i < 1000; i++)
                            {
                                store.Invoke(busy, new object[] { "peer|cam", pixels, 64, 48, 64 * 4 });
                                lock (engineGate) drop.Invoke(busy, new object[] { "peer|cam" });
                            }
                        }
                        catch (Exception ex) { failure = ex; }
                    }));
                    draw.IsBackground = true; changes.IsBackground = true;
                    draw.Start(); changes.Start();
                    bool done = draw.Join(5000) && changes.Join(5000);
                    c.Ok("drawing while cameras change completes without a lock deadlock", done && failure == null);
                    if (done) busy.Leave();
                    else { releasePixels = false; return; } // a failed background worker may still have the source address
                }

                LegacyCallClient legacy = new LegacyCallClient();
                legacy.PutTile("peer", new Bitmap(16, 16));
                legacy.Leave();
                c.Ok("compatibility call leave releases its received pictures", legacy.TileIds().Count == 0);
                legacy.PutTile("peer", new Bitmap(16, 16));
                c.Ok("late compatibility video cannot recreate tiles after leaving", legacy.TileIds().Count == 0);

                ulong id = LiveKitLib.BeginAsync();
                IDictionary waits = (IDictionary)typeof(LiveKitLib).GetField("slots", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
                object slot = waits[id];
                ManualResetEvent doneEvent = (ManualResetEvent)slot.GetType().GetField("Done").GetValue(slot);
                try { LiveKitLib.WaitAsync(id, 0); } catch (TimeoutException) { }
                bool disposed = false;
                try { doneEvent.WaitOne(0, false); } catch (ObjectDisposedException) { disposed = true; }
                c.Ok("a timed-out SDK request releases its kernel wait handle", disposed && !waits.Contains(id));

                using (System.Windows.Forms.Control sync = new System.Windows.Forms.Control())
                {
                    UpdateManager updates = new UpdateManager(sync, new Settings(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "hearth-update-offline.ini")));
                    UpdateInfo offer = new UpdateInfo(); offer.Version = "99.0.0";
                    typeof(UpdateManager).GetField("info", Private).SetValue(updates, offer);
                    typeof(UpdateManager).GetField("staged", Private).SetValue(updates, "offline-stage");
                    updates.InCall = new BoolFunc(delegate { return true; });
                    string message = "";
                    updates.Message += new EventHandler<UpdateMessageArgs>(delegate(object sender, UpdateMessageArgs e) { message = e.Text; });
                    typeof(UpdateManager).GetMethod("ShowReady", Private).Invoke(updates, null);
                    c.Ok("a manually requested ready update waits while a call is active", message.IndexOf("after your call") >= 0 && typeof(UpdateManager).GetField("notice", Private).GetValue(updates) == null);
                    updates.Stop();
                    typeof(UpdateManager).GetMethod("Finished", Private).Invoke(updates, new object[] { new object[] { new UpdateInfo(), "late-stage" }, null });
                    c.Ok("a download finishing after sign-out cannot reopen an update notice", updates.Info == offer && updates.Staged == "offline-stage" && typeof(UpdateManager).GetField("notice", Private).GetValue(updates) == null);
                }
            }
            finally { if (releasePixels) Marshal.FreeHGlobal(pixels); }
        }
    }
}
