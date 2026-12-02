using System;
using System.Collections.Generic;
using OnAirDeck.UnityManager;

// The one-button import (contract v1): when the Manager polls, which request it takes, what the confirm and the install end in,
// what a held request becomes after a reload, and which error answers drop a request.
internal static class ImportChecks
{
    public static void Run(Action<string, Action> check)
    {
        check("import poll: never within 15 s of the last poll, focus triggers at once after that, the periodic poll only with the window open and the editor in front, 60 -> 120 -> 300 s after empty answers", PollTiming);
        check("import poll: blocked while signed out, compiling, in play mode, during a legacy hand-off or while the window is busy", Blocked);
        check("import pick: newest usable Unity request; another target, unknown kind, missing subject, expired or skipped ones are passed over", Pick);
        check("import confirm: the refund warning only for a never-downloaded purchase with Unity files, its own or through a license it grants (F7); Import goes on, Cancel declines, Not this project releases", Confirm);
        check("import resume: a recorded report is posted again, an open confirm is released, a package install is done only when that version is in, else interrupted; old records are forgotten", Resume);
        check("import waiting: a queued .unitypackage is done only when every import is in; cancelled, failed or forgotten imports fail with their code; a hand-off is done when its version is in; an hour without an end is interrupted", Waiting);
        check("import errors: 429, 5xx and no answer keep the request for later; 400, 401, 404, 409 and 410 drop it; failure codes match [a-z0-9_]{1,40}", Errors);
    }

    private static readonly DateTime Now = new DateTime(2026, 10, 31, 3, 20, 0, DateTimeKind.Utc);

    private static void PollTiming()
    {
        const long t = 1000000;
        var P = ImportRequestLogic.Trigger.Periodic;
        Require(ImportRequestLogic.Due(ImportRequestLogic.Trigger.EditorFocus, false, true, 0, t, 0));
        Require(!ImportRequestLogic.Due(ImportRequestLogic.Trigger.EditorFocus, true, true, 0, t, t - 14));
        Require(ImportRequestLogic.Due(ImportRequestLogic.Trigger.EditorFocus, false, true, 0, t, t - 15));
        Require(!ImportRequestLogic.Due(ImportRequestLogic.Trigger.WindowFocus, true, true, 0, t, t - 10));
        Require(ImportRequestLogic.Due(ImportRequestLogic.Trigger.WindowFocus, true, true, 0, t, t - 16));
        Require(!ImportRequestLogic.Due(ImportRequestLogic.Trigger.Load, true, true, 0, t, t - 5));
        Require(!ImportRequestLogic.Due(P, true, true, 0, t, t - 59));
        Require(ImportRequestLogic.Due(P, true, true, 0, t, t - 60));
        Require(!ImportRequestLogic.Due(P, false, true, 0, t, t - 600));
        // Editor in the background: no periodic poll however long it has been; a focus trigger is not held back.
        Require(!ImportRequestLogic.Due(P, true, false, 0, t, t - 6000));
        Require(ImportRequestLogic.Due(ImportRequestLogic.Trigger.WindowFocus, true, false, 0, t, t - 16));
        // Backoff 60 -> 120 -> 300 s.
        Require(!ImportRequestLogic.Due(P, true, true, 1, t, t - 119));
        Require(ImportRequestLogic.Due(P, true, true, 1, t, t - 120));
        Require(!ImportRequestLogic.Due(P, true, true, 2, t, t - 299));
        Require(ImportRequestLogic.Due(P, true, true, 2, t, t - 300));
        Require(!ImportRequestLogic.Due(P, true, true, 9, t, t - 299));
        Require(ImportRequestLogic.PeriodFor(0) == 60);
        Require(ImportRequestLogic.PeriodFor(1) == 120);
        Require(ImportRequestLogic.PeriodFor(2) == 300);
        Require(ImportRequestLogic.PeriodFor(7) == 300);
        // Streak: empty answers climb and stop at 2, a found request resets.
        Require(ImportRequestLogic.NextEmptyStreak(0, false) == 1);
        Require(ImportRequestLogic.NextEmptyStreak(1, false) == 2);
        Require(ImportRequestLogic.NextEmptyStreak(2, false) == 2);
        Require(ImportRequestLogic.NextEmptyStreak(2, true) == 0);
    }

    private static void Blocked()
    {
        Equal(null, ImportRequestLogic.Blocked(true, false, false, false, false));
        Equal("signed_out", ImportRequestLogic.Blocked(false, true, true, true, true));
        Equal("compiling", ImportRequestLogic.Blocked(true, true, false, false, false));
        Equal("play_mode", ImportRequestLogic.Blocked(true, false, true, false, false));
        Equal("legacy_handoff", ImportRequestLogic.Blocked(true, false, false, true, false));
        Equal("busy", ImportRequestLogic.Blocked(true, false, false, false, true));
    }

    private static ImportRequest Item(string id, string expires = "2026-10-31T03:40:00.000Z")
    {
        return new ImportRequest
        {
            request_id = id, target = "unity", kind = "item", item_id = "item-" + id, product_id = "p-" + id, expires_at = expires,
            purchase = new PurchaseItem { name = "Product " + id, item_id = "item-" + id, files = new[] { new PurchaseFile() }, downloaded = false },
            licenses = new LicenseEntry[0],
        };
    }

    private static void Pick()
    {
        var expired = Item("a", "2026-10-31T03:19:59.000Z");
        var warudo = Item("b"); warudo.target = "warudo";
        var odd = Item("c"); odd.kind = "bundle";
        var noItem = Item("d"); noItem.item_id = "";
        var noId = Item("");
        var skipped = Item("e");
        var good = Item("f");
        var older = Item("g");
        var list = new[] { expired, warudo, odd, noItem, noId, skipped, good, older };
        Equal("f", ImportRequestLogic.Pick(list, Now, new HashSet<string> { "e" }).request_id);
        Equal("e", ImportRequestLogic.Pick(list, Now, null).request_id);
        Equal(null, ImportRequestLogic.Pick(null, Now, null));
        // A license request needs its license id; an unreadable expiry is left to the server.
        var license = new ImportRequest { request_id = "l", target = "unity", kind = "license", license_id = "", expires_at = "soon" };
        Require(!ImportRequestLogic.IsUsable(license, Now));
        license.license_id = "lic-1";
        Require(ImportRequestLogic.IsUsable(license, Now));
        // An older server without a target field is still the Unity list (the query asked for unity).
        var untargeted = Item("h"); untargeted.target = "";
        Require(ImportRequestLogic.IsUsable(untargeted, Now));
    }

    private static void Confirm()
    {
        var item = Item("a");
        Require(ImportRequestLogic.WarnsRefund(item));
        Equal("Product a", ImportRequestLogic.ProductName(item));
        item.purchase.downloaded = true;
        Require(!ImportRequestLogic.WarnsRefund(item));
        // Files through a license the item grants (no Unity files on the purchase, MaskMaker): the license download ends the refund too
        // (mark_license_downloaded stamps the item), so a never-downloaded item warns (QA 2026-11-06 F7). Once downloaded it does not.
        var viaLicense = Item("b"); viaLicense.purchase.files = new PurchaseFile[0];
        viaLicense.licenses = new[] { new LicenseEntry { license_id = "lic-b", name = "Tool", versions = new[] { new LicenseVersionEntry { version_id = "v-b" } } } };
        Require(ImportRequestLogic.WarnsRefund(viaLicense));
        viaLicense.purchase.downloaded = true;
        Require(!ImportRequestLogic.WarnsRefund(viaLicense));
        // Nothing for Unity at all (no files, no license version): nothing is downloaded, nothing to warn about.
        var nothing = Item("n"); nothing.purchase.files = new PurchaseFile[0];
        Require(!ImportRequestLogic.WarnsRefund(nothing));
        // The seller's own product: nothing is recorded for the owner.
        var own = Item("o"); own.purchase.source = "own";
        Require(!ImportRequestLogic.WarnsRefund(own));
        // A license request: no purchase (JsonUtility leaves an empty object), the license names the product.
        var license = new ImportRequest
        {
            request_id = "l", target = "unity", kind = "license", license_id = "lic-1",
            purchase = new PurchaseItem(), licenses = new[] { new LicenseEntry { license_id = "lic-1", name = "Licensed Tool" } },
        };
        Require(!ImportRequestLogic.HasPurchase(license));
        Require(!ImportRequestLogic.WarnsRefund(license));
        Equal("Licensed Tool", ImportRequestLogic.ProductName(license));

        Equal(null, ImportRequestLogic.FromChoice((int)ImportChoice.Import));
        Equal(ImportReport.Declined, ImportRequestLogic.FromChoice((int)ImportChoice.Cancel).Report);
        Equal(ImportReport.Release, ImportRequestLogic.FromChoice((int)ImportChoice.NotThisProject).Report);
        Equal("release", ImportRequestLogic.ActionOf(ImportReport.Release));
        Equal("", ImportRequestLogic.ActionOf(ImportReport.None));
    }

    private static void Resume()
    {
        const long t = 2000000;
        Func<string, string> installed = name => name == "com.seller.tool" ? "1.2.0" : "";
        var claim = new ImportClaim { request_id = "r", claim_id = "c", claimed_at = t - 60 };

        claim.phase = ImportRequestLogic.PhaseReport; claim.action = "failed"; claim.code = "download_failed";
        var o = ImportRequestLogic.Resume(claim, t, installed);
        Equal(ImportReport.Failed, o.Report); Equal("download_failed", o.Code);
        claim.action = "done";
        Equal(ImportReport.Done, ImportRequestLogic.Resume(claim, t, installed).Report);
        claim.action = "bogus";
        Equal(null, ImportRequestLogic.Resume(claim, t, installed));

        claim.phase = ImportRequestLogic.PhaseClaimed;
        Equal(ImportReport.Release, ImportRequestLogic.Resume(claim, t, installed).Report);

        claim.phase = ImportRequestLogic.PhaseRunning; claim.package_name = "com.seller.tool"; claim.package_version = "1.2.0";
        Equal(ImportReport.Done, ImportRequestLogic.Resume(claim, t, installed).Report);
        claim.package_version = "1.3.0";
        o = ImportRequestLogic.Resume(claim, t, installed);
        Equal(ImportReport.Failed, o.Report); Equal("interrupted", o.Code);
        claim.package_name = ""; claim.package_version = "";
        Equal("interrupted", ImportRequestLogic.Resume(claim, t, installed).Code);

        claim.claimed_at = t - ImportRequestLogic.MaxRecordAgeSeconds - 1;
        Equal(null, ImportRequestLogic.Resume(claim, t, installed));
        Equal(null, ImportRequestLogic.Resume(new ImportClaim { request_id = "r", phase = ImportRequestLogic.PhaseClaimed }, t, installed));
        Equal(null, ImportRequestLogic.Resume(null, t, installed));
    }

    private static void Waiting()
    {
        const long t = 3000000;
        var results = new Dictionary<string, string> { { "a", "imported" }, { "b", "pending" }, { "c", "cancelled" }, { "d", "failed" }, { "e", "missing" } };
        Func<string, string> result = p => results.ContainsKey(p) ? results[p] : "";
        Func<string, string> installed = name => name == "com.seller.tool" ? "2.0.0" : "";
        var claim = new ImportClaim { request_id = "r", claim_id = "c", phase = ImportRequestLogic.PhaseWaiting, claimed_at = t - 10, wait_since = t - 10 };

        claim.wait_imports = new[] { "a" };
        Equal(ImportReport.Done, ImportRequestLogic.Settle(claim, t, result, installed).Report);
        claim.wait_imports = new[] { "a", "b" };
        Equal(ImportReport.Waiting, ImportRequestLogic.Settle(claim, t, result, installed).Report);
        claim.wait_imports = new[] { "a", "c" };
        Equal("cancelled", ImportRequestLogic.Settle(claim, t, result, installed).Code);
        claim.wait_imports = new[] { "d" };
        Equal("import_failed", ImportRequestLogic.Settle(claim, t, result, installed).Code);
        claim.wait_imports = new[] { "e" };
        Equal("import_failed", ImportRequestLogic.Settle(claim, t, result, installed).Code);
        claim.wait_imports = new[] { "unknown" };
        Equal("interrupted", ImportRequestLogic.Settle(claim, t, result, installed).Code);
        claim.wait_imports = new[] { "b" };
        claim.wait_since = t - ImportRequestLogic.MaxWaitSeconds - 1;
        Equal("interrupted", ImportRequestLogic.Settle(claim, t, result, installed).Code);
        // Resume after a reload goes through the same rules.
        claim.wait_since = t - 10;
        Equal(ImportReport.Waiting, ImportRequestLogic.Resume(claim, t, installed, result).Report);

        var handoff = new ImportClaim { request_id = "r", claim_id = "c", phase = ImportRequestLogic.PhaseWaiting, claimed_at = t, wait_since = t, wait_package = true, package_name = "com.seller.tool", package_version = "2.0.0" };
        Equal(ImportReport.Done, ImportRequestLogic.Settle(handoff, t, result, installed).Report);
        // The installer's own state decides: in place but still checking waits, stopped fails, done needs the version too.
        Equal(ImportReport.Waiting, ImportRequestLogic.Settle(handoff, t, result, installed, p => "pending").Report);
        Equal("install_failed", ImportRequestLogic.Settle(handoff, t, result, installed, p => "stopped").Code);
        Equal(ImportReport.Done, ImportRequestLogic.Settle(handoff, t, result, installed, p => "done").Report);
        handoff.package_version = "2.1.0";
        Equal("install_failed", ImportRequestLogic.Settle(handoff, t, result, installed, p => "done").Code);
        Equal(ImportReport.Waiting, ImportRequestLogic.Settle(handoff, t, result, installed).Report);
        handoff.wait_since = t - ImportRequestLogic.MaxWaitSeconds - 1;
        Equal("interrupted", ImportRequestLogic.Settle(handoff, t, result, installed).Code);
        Equal(ImportReport.Waiting, ImportOutcome.WaitForImports(new List<string> { "x" }).Report);

        // A reload ended the install path after it queued imports (the queue told the record first): the imports decide.
        var running = new ImportClaim { request_id = "r", claim_id = "c", phase = ImportRequestLogic.PhaseRunning, claimed_at = t - 10, wait_imports = new[] { "a" } };
        Equal(ImportReport.Done, ImportRequestLogic.Resume(running, t, installed, result).Report);
        running.wait_imports = new[] { "b" };
        Equal(ImportReport.Waiting, ImportRequestLogic.Resume(running, t, installed, result).Report);
        running.wait_imports = new string[0];
        Equal("interrupted", ImportRequestLogic.Resume(running, t, installed, result).Code);

        // A package install that handed off: an imported installer is not the end; the hand-off and the version are.
        var handedOff = new ImportClaim { request_id = "r", claim_id = "c", phase = ImportRequestLogic.PhaseRunning, claimed_at = t - 10, package_name = "com.seller.tool", package_version = "2.0.0", wait_imports = new[] { "a" } };
        Equal(ImportReport.Waiting, ImportRequestLogic.Resume(handedOff, t, installed, result, p => "pending").Report);
        Equal("install_failed", ImportRequestLogic.Resume(handedOff, t, installed, result, p => "stopped").Code);
        Equal(ImportReport.Done, ImportRequestLogic.Resume(handedOff, t, installed, result, p => "done").Report);
        // No hand-off: a plain package install, the version decides at once.
        var plain = new ImportClaim { request_id = "r", claim_id = "c", phase = ImportRequestLogic.PhaseRunning, claimed_at = t - 10, package_name = "com.seller.tool", package_version = "2.0.0" };
        Equal(ImportReport.Done, ImportRequestLogic.Resume(plain, t, installed, result, p => "").Report);
        plain.package_version = "3.0.0";
        Equal("interrupted", ImportRequestLogic.Resume(plain, t, installed, result, p => "").Code);
    }

    private static void Errors()
    {
        foreach (var status in new long[] { 0, 429, 500, 503 }) Equal(ImportErrorHandling.RetryLater, ImportRequestLogic.OnError(status));
        foreach (var status in new long[] { 400, 401, 404, 409, 410 }) Equal(ImportErrorHandling.Drop, ImportRequestLogic.OnError(status));
        Require(ImportRequestLogic.IsValidCode("device_limit"));
        Require(!ImportRequestLogic.IsValidCode("Device-Limit"));
        Require(!ImportRequestLogic.IsValidCode(new string('a', 41)));
        Equal("install_failed", ImportOutcome.Failed("bad code!").Code);
        Equal("cancelled", ImportOutcome.Failed("cancelled").Code);
    }

    private static void Require(bool condition) { if (!condition) throw new Exception("Assertion failed"); }
    private static void Equal(object expected, object actual) { if (!object.Equals(expected, actual)) throw new Exception("Expected " + expected + ", got " + actual); }
}
