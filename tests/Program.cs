using System;
using System.Collections.Generic;
using System.IO;
using Runeskald.Pure;

namespace Runeskald.Tests
{
    /// <summary>Game-free tests of the wire layer, limits, compatibility rules and codecs. Exit code 0 = all passed.</summary>
    internal static partial class Program
    {
        private static int _passed, _failed;

        private static int Main()
        {
            Run("ChannelHash is stable FNV-1a", ChannelHashStable);
            Run("Small message: one frame, not compressed", SmallMessage);
            Run("Empty message round trip", EmptyMessage);
            Run("Large random message: fragments in order", () => LargeRoundTrip(false, false));
            Run("Large random message: fragments in reverse order", () => LargeRoundTrip(true, false));
            Run("Large repetitive message is compressed and round trips", () => LargeRoundTrip(false, true));
            Run("Message over MaxMessageBytes is refused at send", OversizeSend);
            Run("Announced size over limit is refused before allocation", OversizeAnnounced);
            Run("Bad magic and wrong protocol are refused", BadMagicProtocol);
            Run("Truncated frame is refused", TruncatedFrame);
            Run("Fragment count not fitting the size is refused", BadFragmentCount);
            Run("Fragment index out of range is refused", BadFragmentIndex);
            Run("Duplicate fragment drops the message", DuplicateFragment);
            Run("Fragment header differing from earlier fragments is refused", DifferingHeader);
            Run("Pending message limit", PendingMessageLimit);
            Run("Pending byte limit", PendingByteLimit);
            Run("Unfinished messages expire", Expiry);
            Run("Decompression bomb (more data than announced) is refused", InflateBomb);
            Run("Compressed data shorter than announced is refused", InflateShort);
            Run("Uncompressed frame with differing sizes is refused", UncompressedSizeMismatch);
            Run("Token bucket burst and refill", TokenBucketWorks);
            Run("WireLimits.Validate rejects bad settings", LimitsValidate);
            Run("SemVer parsing and ordering", SemVerWorks);
            Run("Gamepad bindings: reading and writing", ChordReading);
            Run("Key field: which key was meant", KeyCaptureWorks);
            Run("Hotkeys: shared keys", HotkeyConflicts);
            Run("Main menu: order and room", MenuOrderAndRoom);
            Run("Key hints: which are shown", HintChoice);
            Run("Stand-ins: names and addresses", StandInNames);
            Run("Stand-ins: which file fits a type", StandInFiles);
            Run("Stand-ins: messages", StandInMessages);
            Run("ModelRules: pink materials, placeholder note, networking", ModelRulesWork);
            Run("ModServices: ids, one provider per id, owner check", ServiceIdsAndProviders);
            Run("ModServices: missing reasons, versions, type mismatch without a cast", ServiceLookupReasons);
            Run("ModServices: a waiting callback fires once in either load order", ServiceCallbacksFireOnce);
            Run("ItemValues: key prefix, byte limits per key, value and mod, stack warning", ItemKeyRulesWork);
            Run("Compatibility: matching lists pass", CompatPass);
            Run("Compatibility: EveryoneMustHave missing on client", CompatMissingClient);
            Run("Compatibility: EveryoneMustHave missing on server", CompatMissingServer);
            Run("Compatibility: ClientMustHave / ServerMustHave directions", CompatDirections);
            Run("Compatibility: stricter rule wins", CompatStricter);
            Run("Compatibility: minimum other version both ways", CompatMinimum);
            Run("Compatibility: NotChecked and VersionCheckOnly", CompatLoose);
            Run("Compatibility: verdict is the same on both sides", CompatSymmetric);
            Run("Compatibility: every refusal line names the mod, both versions and what to do", CompatMessagesSayWhatToDo);
            Run("Hello codec round trip", HelloRoundTrip);
            Run("Hello codec refuses bad input", HelloBadInput);
            Run("Hello v1 wire bytes are unchanged (1.0.x interop)", JoinHelloV1BytesUnchanged);
            Run("Package ids: valid and invalid forms", JoinPackageIdForms);
            Run("Package ids: Thunderstore URL", JoinPackageIdUrl);
            Run("Package ids: install folder rule", JoinPackageIdInstallFolder);
            Run("Compatibility problems carry action, mod name and both versions", JoinProblemActions);
            Run("Handshake mismatch problem points at Runeskald", JoinHandshakeProblem);
            Run("Join report: grouped list with links, no link when id unknown", JoinClipboardText);
            Run("Jotunn: hello entries are NotChecked, skip listed ids", JotunnHelloEntriesUnchecked);
            Run("Jotunn: its mods never make Runeskald refuse a join", JotunnEntriesNeverRefuse);
            Run("Jotunn: ServerHas asks Jotunn when the hello does not name the mod", JotunnServerAnswer);
            Run("Jotunn: rule names and report lines", JotunnNamesAndReport);
            Run("Jotunn: join log names mods the server lacks or has in another version", JotunnServerDifferences);
            Run("Join report: screen text is capped with 'and N more'", JoinScreenText);
            Run("Join report: reject text bytes are unchanged for 1.0.x clients", JoinRejectTextBytesUnchanged);
            Run("Hello ext round trip (offer and announce)", JoinExtRoundTrip);
            Run("Hello ext refuses bad input, skips unknown records", JoinExtBadInput);
            Run("Join terms: round trip, size limit, skipped by older readers", JoinTermsRecord);
            Run("Join terms: game version verdict and texts", JoinGameVersionRules);
            Run("Join order: config first only for 1.3.0 clients; short refusal hides mod names", JoinOrderAndShortText);
            Run("Hello ext announce fits its 256 KiB channel or fails closed", JoinAnnounceFitsChannel);
            Run("Reject block round trip", JoinRejectBlockRoundTrip);
            Run("Reject block fits its byte budget", JoinRejectBlockBudget);
            Run("Reject text plus block fit the 64 KiB reject channel", JoinRejectFitsChannelWithText);
            Run("Long messages are cut on a UTF-8 character boundary", JoinUtf8Cut);
            Run("Runeskald handshake channel hashes do not collide", JoinChannelNamesDistinct);
            Run("Config codec round trip (snapshots and edit)", ConfigRoundTrip);
            Run("Config codec refuses truncated and trailing data", ConfigBadInput);
            Run("Session kind from the game's flags (single player, host, client, dedicated)", SessionKinds);
            Run("GameHash matches Valheim's GetStableHashCode reference values", GameHashValues);
            Run("Skill id formula and refusals", SkillIdRules);
            Run("Command line splitting with quotes and escapes", CommandLineSplit);
            Run("Command access rules", CommandAccessRules);
            Run("Key/value data codec round trip with awkward text", KvRoundTrip);
            Run("Key/value data codec refuses bad files", KvBadInput);
            Run("Loopback queue keeps order and its byte limit", LoopbackOrder);
            Run("ReadyGate: actions queued before a session wait for its Ready", ReadyGateBeforeSession);
            Run("ReadyGate: ready runs once, session end drops waiting actions", ReadyGateOnceAndEnd);
            Run("Config readiness on a client waits for the server snapshot", ConfigReadinessRules);
            Run("Messages wait while the loading screen covers the HUD", MessagesWaitForLoadingScreen);
            Run("Center messages are shown one after another, not replaced", CenterMessagesDoNotReplaceEachOther);
            Run("Top-left messages go at once on a clear screen", TopLeftMessagesGoAtOnce);
            Run("Waiting message limit and session end", MessageLimitAndSessionEnd);
            Run("Command admission waits for the game's command table", CommandAdmissionOrder);
            Run("World stores load on first use in a world, never before", WorldStoresLazyLoad);
            Run("World stores never save over a file that could not be read", WorldStoresReadFailed);
            Run("Compressed frame announcing more than deflate can make is refused before any buffer", InflateBombRefusedBeforeBuffer);
            Run("Our own best-case compression still passes the inflate bound", HonestCompressionStillAccepted);
            Run("Message admission is asked once, at the first frame, and refusal buffers nothing", AdmissionAskedOncePerMessage);
            Run("Unaccepted clients reach only the handshake channels", PeerGateRules);
            Run("A name that is not loaded is not listed again on every lookup", LookupMissDoesNotRelist);
            Run("A destroyed entry is found again after assets change", LookupDestroyedEntryRelistsOnce);
            Run("Translation sheets: quotes, separators, comments, bad rows", TranslationSheets);
            Run("Translation YAML: flat words, quotes, blocks, and what is refused", TranslationYaml);
            Run("Translation table: owners, conflicts, corrections, taking a mod out", TranslationOwners);
            Run("Translation languages: nearest name, valid names, file formats", TranslationLanguageRules);
            Run("Translation resource names give a language or none, never an exception", TranslationResourceNames);
            Run("A synced file keeps the player's own value while server values are applied", ConfigSaveKeepsLocal);
            Run("Ownership: single player owns at once, no message", OwnSinglePlayer);
            Run("Ownership: an unowned object is claimed", OwnUnownedIsClaimed);
            Run("Ownership: a client gets an object from the host", OwnClientAsksHost);
            Run("Ownership: a client gets an object from a dedicated server", OwnDedicatedServerOwner);
            Run("Ownership: client to client through a server without Runeskald", OwnClientAsksClientThroughServer);
            Run("Ownership: an open chest stays with its owner", OwnRefusedInUse);
            Run("Ownership: a mod guard can refuse", OwnRefusedByGuard);
            Run("Ownership: a held object is refused until the hold ends", OwnRefusedHeldThenFree);
            Run("Ownership: holds end at 10 s and on release", OwnHoldCappedAtTenSeconds);
            Run("Ownership: an owner without Runeskald times out once", OwnOwnerWithoutRuneskaldTimesOut);
            Run("Ownership: granted only after the owner's data arrived", OwnReplyBeforeDataWaitsForData);
            Run("Ownership: a moved owner is asked once more", OwnOwnerMovedRetriesNewOwner);
            Run("Ownership: not owner twice gives up", OwnNotOwnerTwiceGivesUp);
            Run("Ownership: a destroyed object answers Gone", OwnObjectGone);
            Run("Ownership: forged, unknown and late replies are ignored", OwnForgedAndLateRepliesIgnored);
            Run("Ownership: session end ends requests", OwnSessionEndEndsRequests);
            Run("Ownership: a throwing mod callback is contained", OwnThrowingCallbackIsContained);
            Run("Ownership: the old unasked claim duplicates items (test sees it)", OwnOldClaimDuplicates);
            Run("Ownership: requests never lose or duplicate items", OwnRequestsNeverDuplicate);
            Run("Ownership: 40 random rounds, 7 games, 3 chests keep every item", OwnManyPeersStress);
            Run("Owner message: delivered on the owner, sender kept", MsgDeliveredOnOwner);
            Run("Owner message: the local owner handles it before SendToOwner returns", MsgLocalOwnerAtOnce);
            Run("Owner message: a former owner forwards to the new owner", MsgFormerOwnerForwards);
            Run("Owner message: a forwarded message waits for the hand-over data (no bounce back)", MsgForwardWaitsForData);
            Run("Owner message: a game that gave the object to the sender sends it back once, after the wait", MsgBackToTheSenderThatGotIt);
            Run("Owner message: the old owner's message to the new owner waits there for the data", MsgOldOwnerToNewOwnerWaits);
            Run("Owner message: forwarding stops after two hops and waits", MsgHopLimitWaits);
            Run("Owner message: dropped when nobody takes the object in time", MsgNobodyTakesItDropped);
            Run("Owner message: unknown object is dropped at once", MsgUnknownObjectDropped);
            Run("Owner message: a hop count no Runeskald game sends is dropped (no extra forwards)", MsgBadHopCountDropped);
            Run("Owner message: the waiting list is bounded", MsgWaitingListBounded);
            Run("Owner message: ack after a hand-over (old drop rule duplicates fuel, test sees it)", MsgOldRuleDuplicatesFuel);
            Run("Owner message: ack after a hand-over keeps fuel exact with forwarding", MsgForwardKeepsFuelExact);
            Run("Owner message: 40 random rounds with hand-overs keep fuel exact", MsgRandomHandOversKeepFuel);
            Run("Ownership batch: an empty batch finishes at seal", BatchEmptyFinishesAtSeal);
            Run("Ownership batch: synchronous answers finish once, at seal", BatchSynchronousOnceAtSeal);
            Run("Ownership batch: finishes on the last late answer with granted and refused lists", BatchLateAnswerFinishes);
            Run("Ownership batch: repeated answers for one object are ignored", BatchRepeatedAnswersIgnored);
            Run("Ownership batch: a throwing callback is contained", BatchThrowingCallbackContained);
            Run("Ownership batch over the network: client asks three chests (one open, one free, one owner without Runeskald)", BatchOverNetwork);
            Run("Ownership: holds are per holder (one holder's release leaves another's hold)", HoldsPerHolder);
            Run("Ownership: after a Granted reply the asker waits a bounded time for late data", GrantedWaitsForLateData);
            Run("OwnershipSet: objects already mine are never requested", SetMineNeverRequested);
            Run("OwnershipSet: at most MaxPending open requests and no two starts closer than MinSecondsBetweenRequests", SetPendingAndGapLimits);
            Run("OwnershipSet: needed objects are asked before not-needed ones, each group in list order", SetNeededFirstInOrder);
            Run("OwnershipSet: Held, InUse and Refused wait BusyRetrySeconds, then the object is asked again", SetBusyWaitsThenAsks);
            Run("OwnershipSet: NoAccess waits NoAccessRetrySeconds", SetNoAccessWaits);
            Run("OwnershipSet: NoAnswer skips every object of that owner for SilentOwnerSeconds", SetSilentOwnerSkipped);
            Run("OwnershipSet: an owner change ends a wait at once", SetOwnerChangeEndsWait);
            Run("OwnershipSet: a lost object is asked again only while needed and not before KeepSeconds", SetLostAskedOnlyWhenNeeded);
            Run("OwnershipSet: Gone drops the entry; Ended resets the planner and the silent-owner memory", SetGoneAndEnded);
            Run("OwnershipSet: the same object given twice counts once", SetDuplicateKeysCountOnce);
            Run("OwnershipSet: synchronous Granted, Gone and Ended inside Tick", SetSynchronousAnswersInTick);
            Run("OwnershipSet: objects nobody owns are taken at once without request slots", SetUnownedTakeNoSlots);
            Run("OwnershipSet: answers after Stop or for an older request are ignored", SetLateAnswersIgnored);
            Run("OwnershipSet: KeepSeconds is clamped to the 10 s hold limit", SetKeepClamped);
            Run("OwnershipSet: a NoAnswer for an object owned by then is not a silent owner", SetLateDataNotSilent);
            Run("OwnershipSet: two idle games settle after one hand-over", SetsIdleSettle);
            Run("OwnershipSet: two games that both need one chest swap it at most once per KeepSeconds and keep every item", SetsBothNeedSwapRarely);
            Run("OwnershipSet: a game that keeps using a chest keeps it; the other gets it after the use stops", SetsContinuousUseKeeps);
            Run("OwnershipSet: an owner without Runeskald is asked once and never claimed", SetsSilentOwnerNeverClaimed);
            Run("OwnershipSet: Stop ends only its own keeps and gives nothing away", SetsStopKeepsOthersHoldAndOwnership);
            Run("Content fingerprint ignores order and duplicates", ContentHashOrderFree);
            Run("Content fingerprint changes with one name or kind, per owner only", ContentHashSensitive);
            Run("Only owners on both sides are compared", ContentDifferingOwners);
            Run("Content diff lists what each side lacks", ContentDiffExact);
            Run("Content decision for every client state and policy", ContentDecideTable);
            Run("Content problem lines name the mod and both entry counts", ContentProblemText);
            Run("Content fingerprint handed out is a copy (callers cannot change the join check)", ContentHashesCopyIsSeparate);
            Run("Recipes and prefabs added through Items/Pieces belong to the calling mod (source check)", ContentRecipeOwnerViaItems);
            Run("Report scrubber removes Steam ids, platform ids and PlayFab ids", ScrubIds);
            Run("Report scrubber removes IP addresses and keeps times and versions", ScrubIps);
            Run("Report scrubber removes Windows, UNC and home paths; the BepInEx root becomes 'BepInEx'", ScrubPaths);
            Run("Report scrubber removes known names case-insensitively, longest first, as whole words", ScrubNames);
            Run("Report scrubber skips names under 3 characters and report words like 'server'", ScrubSkipsShortAndReportWords);
            Run("Report scrubber leaves a clean report unchanged and running it twice gives the same text", ScrubIdempotent);
            Run("Report text values are fingerprinted, other values shown", ReportFingerprint);
            Run("Report document caps its size and says how much was cut", ReportDocumentCap);
            Run("Report file names sort by time; only the oldest beyond the keep count are deleted, foreign files never", ReportFileNames);
            Run("Recent log lines keep the newest 50, in order, oldest dropped first", RecentLinesKeepNewest);
            Run("Traffic counter adds sent, received and refused messages and bytes", TrafficCounterAdds);
            Run("Admin codec: overview round trip keeps every field and mod list", AdminOverviewRoundTrip);
            Run("Admin list: full id or, for Steam, the bare number, as the server reads it", AdminListForms);
            Run("Admin codec: config view round trip with options, min, max and flags", AdminConfigViewRoundTrip);
            Run("Admin codec refuses truncated data, trailing bytes, over-limit counts and unknown protocols", AdminCodecRefusesBadInput);
            Run("Admin codec cuts long text on a UTF-8 character boundary", AdminCodecCutsOnCharacterBoundary);
            Run("Admin codec: a config view over the reply limit marks the remaining mods as not shown", AdminViewOverLimitMarksRest);
            Run("Admin codec: an overview of 8 peers with 1 MiB mod lists stays under the channel max", AdminOverviewStaysUnderChannelMax);
            Run("Edit result codec round trip, and bad input refused", EditResultRoundTrip);
            Run("Config edit rules: every result", ConfigEditRulesEveryResult);
            Run("Config edit form checks values before sending", ConfigEditFormChecks);
            Run("Edit tracker: an answer matches the oldest pending edit of the same entry", EditTrackerOldestFirst);
            Run("Edit tracker: a time-out answers NoAnswer once; a late answer is ignored; Reset answers Ended", EditTrackerTimeoutAndReset);
            Run("Edit tracker: a throwing callback is contained", EditTrackerThrowingCallback);
            Run("Edit tracker: a ConfigurationManager edit and a panel edit of one entry each get their own answer", EditTrackerBothEditPaths);
            Run("Edit results reach their sender: two admins, one entry, and the loopback path", EditResultsReachTheirSender);
            Run("Edit results go only to the local player and clients with Runeskald 1.1.0 or newer", EditResultOnlyToNewClients);
            Run("Admin features per session kind", AdminFeaturesPerSession);
            Run("Panel hotkey opens only in a session with no game window, always closes", PanelHotkeyRules);
            Run("Mod matrix: same, different, missing, extra and unknown", ModMatrixCases);
            Run("Ownership counters count finished requests by result, and HoldCount follows Hold, Release and expiry", OwnershipCounters);
            Run("State: codec round trip keeps every field", StateCodecRoundTrip);
            Run("State: codec refuses bad and hostile input", StateCodecBadInput);
            Run("State: refusal reasons are cut to 512 UTF-8 bytes", StateReasonByteBound);
            Run("State: store ids and keys", StateIdsAndKeys);
            Run("State: store core set, remove, Unchanged", StateStoreCoreBasics);
            Run("State: entry, byte and server total limits", StateStoreCoreLimits);
            Run("State: compare-and-set and Conflict order", StateCompareAndSet);
            Run("State: one frame's changes coalesce into one delta", StateDeltaCoalescing);
            Run("State: delta rule and overlapping full copy", StateDeltaRuleCases);
            Run("State: ClientWrites access rules", StateAccessRulesCases);
            Run("State: client readiness and old servers", StateReadinessCases);
            Run("State: single player request through the loopback", StateSimSinglePlayer);
            Run("State: host and client", StateSimHostAndClient);
            Run("State: dedicated server, 2 clients, 40 random rounds", StateSimDedicatedStress);
            Run("State: late joiner gets one full copy", StateSimLateJoiner);
            Run("State: refusals and a throwing validator", StateSimRefusals);
            Run("State: lost delta found and resynced once", StateSimGap);
            Run("State: lost full copy and lost last delta found by reply revisions", StateSimDroppedSnapshotAndLastDelta);
            Run("State: store the server lacks, server without synced state", StateSimMissingStore);
            Run("State: a Request before the server is known waits, old servers get nothing", StateSimRequestBeforeKnown);
            Run("State: stores made mid-session", StateSimMidSessionStores);
            Run("State: delta overflow sends a full copy", StateSimDeltaOverflow);
            Run("State: Replicate off and the server total limit", StateSimReplicateAndTotal);
            Run("State: host player and client racing compare-and-set", StateSimHostRace);
            Run("State: disconnect after Applied gives Failed", StateSimDisconnect);
            Run("State: event queue order and errors", StateEventsQueue);
            Run("State: persistence load rules", StatePersistenceRules);
            Run("State: persistence writes, migration, blocked writes, reserved prefix", StatePersistenceWrites);
            Run("State: session lifecycle", StateSessionLifecycle);
            Run("Card: texts from strangers are cleaned", CardTexts);
            Run("Card: bytes round trip, unknown records, broken bytes", CardBytes);
            Run("Card: Steam values stay small, old and broken values are refused", CardValues);
            Run("Card: the verdict is the join check", CardVerdicts);
            Run("Card: memory of visited servers", CardMemoryFile);

            Console.WriteLine();
            Console.WriteLine("Runeskald tests: " + _passed + " passed, " + _failed + " failed.");
            return _failed == 0 ? 0 : 1;
        }

        private static void Run(string name, Action test)
        {
            try { test(); _passed++; Console.WriteLine("[ok]   " + name); }
            catch (Exception e) { _failed++; Console.WriteLine("[bad]  " + name + ": " + e.Message); }
        }

        private static void Check(bool condition, string what) { if (!condition) throw new Exception(what); }

        private static WireLimits Small()
        {
            // Small limits keep the tests fast while exercising the same code paths.
            return new WireLimits { MaxMessageBytes = 256 * 1024, FragmentPayloadBytes = 4096, MaxPendingBytesPerPeer = 512 * 1024, MaxPendingMessagesPerPeer = 3, ReassemblyTimeoutSeconds = 5, CompressThresholdBytes = 512 };
        }

        private static byte[] Random(int n, int seed)
        {
            var r = new Random(seed);
            var b = new byte[n];
            r.NextBytes(b);
            return b;
        }

        private static bool Same(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        private static byte[] Frame(byte flags, int channel, uint id, uint corr, int sent, int original, ushort index, ushort count, byte[] slice, byte magic = Wire.Magic, byte protocol = Wire.Protocol)
        {
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            w.Write(magic); w.Write(protocol); w.Write(flags); w.Write(channel); w.Write(id); w.Write(corr);
            w.Write(sent); w.Write(original); w.Write(index); w.Write(count);
            if (slice != null) w.Write(slice);
            return ms.ToArray();
        }

        private static void ChannelHashStable()
        {
            // FNV-1a 32 of "a" is 0xE40C292C.
            Check(Wire.ChannelHash("a") == unchecked((int)0xE40C292C), "FNV-1a of 'a'");
            Check(Wire.ChannelHash("runeskald/hello") == Wire.ChannelHash("runeskald/hello"), "same name same hash");
            Check(Wire.ChannelHash("runeskald/hello") != Wire.ChannelHash("runeskald/config"), "different names differ");
        }

        private static void SmallMessage()
        {
            var l = Small();
            var payload = Random(100, 1);
            var frames = Wire.Encode(7, 1, 0, FrameFlags.None, payload, l);
            Check(frames.Count == 1, "one frame");
            Check(frames[0].Length == Wire.HeaderBytes + 100, "frame length");
            var r = new Reassembler(l).Accept(frames[0], 0);
            Check(r.Status == AcceptStatus.Complete && Same(r.Message.Payload, payload) && r.Message.ChannelHash == 7, "round trip");
        }

        private static void EmptyMessage()
        {
            var l = Small();
            var frames = Wire.Encode(7, 2, 0, FrameFlags.Request, new byte[0], l);
            Check(frames.Count == 1, "one frame");
            var r = new Reassembler(l).Accept(frames[0], 0);
            Check(r.Status == AcceptStatus.Complete && r.Message.Payload.Length == 0 && r.Message.Flags == FrameFlags.Request, "empty round trip with flags");
        }

        private static void LargeRoundTrip(bool reverse, bool repetitive)
        {
            var l = Small();
            byte[] payload = repetitive ? new byte[200000] : Random(200000, 2);
            if (repetitive) for (int i = 0; i < payload.Length; i++) payload[i] = (byte)(i % 7);
            var frames = Wire.Encode(9, 3, 77, FrameFlags.Response, payload, l);
            if (repetitive) Check((frames[0][2] & (byte)FrameFlags.Compressed) != 0, "compressed flag set");
            else Check(frames.Count == (200000 + 4095) / 4096, "fragment count " + frames.Count);
            if (reverse) frames.Reverse();
            var re = new Reassembler(l);
            AcceptResult r = default(AcceptResult);
            for (int i = 0; i < frames.Count; i++)
            {
                r = re.Accept(frames[i], 0);
                if (i < frames.Count - 1) Check(r.Status == AcceptStatus.Incomplete, "incomplete until the last fragment (" + r.Reason + ")");
            }
            Check(r.Status == AcceptStatus.Complete, "complete: " + r.Reason);
            Check(Same(r.Message.Payload, payload), "payload equal");
            Check(r.Message.CorrelationId == 77 && r.Message.Flags == FrameFlags.Response, "header fields kept, compressed flag removed");
            Check(re.PendingMessages == 0 && re.PendingBytes == 0, "nothing left pending");
        }

        private static void OversizeSend()
        {
            var l = Small();
            bool threw = false;
            try { Wire.Encode(1, 1, 0, FrameFlags.None, new byte[l.MaxMessageBytes + 1], l); } catch (ArgumentException) { threw = true; }
            Check(threw, "Encode must throw");
        }

        private static void OversizeAnnounced()
        {
            var l = Small();
            var f = Frame(0, 1, 1, 0, int.MaxValue, int.MaxValue, 0, 1, new byte[0]);
            var r = new Reassembler(l).Accept(f, 0);
            Check(r.Status == AcceptStatus.Rejected, "rejected");
            var f2 = Frame((byte)FrameFlags.Compressed, 1, 1, 0, 10, l.MaxMessageBytes + 1, 0, 1, new byte[10]);
            Check(new Reassembler(l).Accept(f2, 0).Status == AcceptStatus.Rejected, "announced original over limit rejected");
        }

        private static void BadMagicProtocol()
        {
            var l = Small();
            Check(new Reassembler(l).Accept(Frame(0, 1, 1, 0, 1, 1, 0, 1, new byte[1], magic: 0x00), 0).Status == AcceptStatus.Rejected, "magic");
            Check(new Reassembler(l).Accept(Frame(0, 1, 1, 0, 1, 1, 0, 1, new byte[1], protocol: 99), 0).Status == AcceptStatus.Rejected, "protocol");
        }

        private static void TruncatedFrame()
        {
            var l = Small();
            Check(new Reassembler(l).Accept(new byte[5], 0).Status == AcceptStatus.Rejected, "short header");
            Check(new Reassembler(l).Accept(null, 0).Status == AcceptStatus.Rejected, "null");
            Check(new Reassembler(l).Accept(Frame(0, 1, 1, 0, 10, 10, 0, 1, new byte[9]), 0).Status == AcceptStatus.Rejected, "slice shorter than announced");
        }

        private static void BadFragmentCount()
        {
            var l = Small();
            Check(new Reassembler(l).Accept(Frame(0, 1, 1, 0, 100, 100, 0, 5, new byte[100]), 0).Status == AcceptStatus.Rejected, "count 5 for 100 bytes");
        }

        private static void BadFragmentIndex()
        {
            var l = Small();
            Check(new Reassembler(l).Accept(Frame(0, 1, 1, 0, 8192, 8192, 2, 2, new byte[4096]), 0).Status == AcceptStatus.Rejected, "index 2 of 2");
        }

        private static void DuplicateFragment()
        {
            var l = Small();
            var frames = Wire.Encode(1, 5, 0, FrameFlags.None, Random(10000, 3), l);
            var re = new Reassembler(l);
            Check(re.Accept(frames[0], 0).Status == AcceptStatus.Incomplete, "first");
            Check(re.Accept(frames[0], 0).Status == AcceptStatus.Rejected, "duplicate rejected");
            Check(re.PendingMessages == 0 && re.PendingBytes == 0, "message dropped");
        }

        private static void DifferingHeader()
        {
            var l = Small();
            var re = new Reassembler(l);
            Check(re.Accept(Frame(0, 1, 9, 0, 8192, 8192, 0, 2, new byte[4096]), 0).Status == AcceptStatus.Incomplete, "first");
            Check(re.Accept(Frame(0, 2, 9, 0, 8192, 8192, 1, 2, new byte[4096]), 0).Status == AcceptStatus.Rejected, "other channel, same id");
            Check(re.PendingMessages == 0, "dropped");
        }

        private static void PendingMessageLimit()
        {
            var l = Small(); // 3 messages
            var re = new Reassembler(l);
            for (uint id = 1; id <= 3; id++) Check(re.Accept(Frame(0, 1, id, 0, 8192, 8192, 0, 2, new byte[4096]), 0).Status == AcceptStatus.Incomplete, "pending " + id);
            Check(re.Accept(Frame(0, 1, 4, 0, 8192, 8192, 0, 2, new byte[4096]), 0).Status == AcceptStatus.Rejected, "fourth refused");
        }

        private static void PendingByteLimit()
        {
            var l = Small();
            l.MaxPendingMessagesPerPeer = 100;
            l.MaxPendingBytesPerPeer = l.MaxMessageBytes; // 256 KiB
            var re = new Reassembler(l);
            int big = 200 * 1024;
            ushort count = (ushort)((big + 4095) / 4096);
            Check(re.Accept(Frame(0, 1, 1, 0, big, big, 0, count, new byte[4096]), 0).Status == AcceptStatus.Incomplete, "first big");
            Check(re.Accept(Frame(0, 1, 2, 0, big, big, 0, count, new byte[4096]), 0).Status == AcceptStatus.Rejected, "second big over byte limit");
        }

        private static void Expiry()
        {
            var l = Small(); // 5 s
            var re = new Reassembler(l);
            Check(re.Accept(Frame(0, 1, 1, 0, 8192, 8192, 0, 2, new byte[4096]), 0).Status == AcceptStatus.Incomplete, "pending");
            Check(re.Expire(4) == 0, "not yet");
            Check(re.Expire(6) == 1 && re.PendingBytes == 0, "expired after timeout");
            // A late last fragment starts a new pending message instead of completing a stale one.
            Check(re.Accept(Frame(0, 1, 1, 0, 8192, 8192, 1, 2, new byte[4096]), 6).Status == AcceptStatus.Incomplete, "late fragment does not complete");
        }

        private static void InflateBomb()
        {
            var big = new byte[100000];
            var packed = Wire.Deflate(big);
            byte[] result;
            Check(!Wire.TryInflate(packed, 1000, out result), "more data than announced refused");
            var l = Small();
            var f = Frame((byte)FrameFlags.Compressed, 1, 1, 0, packed.Length, 1000, 0, (ushort)Math.Max(1, (packed.Length + 4095) / 4096), packed.Length <= 4096 ? packed : null);
            if (packed.Length <= 4096) Check(new Reassembler(l).Accept(f, 0).Status == AcceptStatus.Rejected, "reassembler refuses the bomb");
        }

        private static void InflateShort()
        {
            var packed = Wire.Deflate(new byte[500]);
            byte[] result;
            Check(!Wire.TryInflate(packed, 600, out result), "less data than announced refused");
            Check(Wire.TryInflate(packed, 500, out result) && result.Length == 500, "exact size accepted");
            Check(!Wire.TryInflate(new byte[] { 0xFF, 0xFF, 0xFF }, 10, out result), "broken stream refused");
        }

        private static void UncompressedSizeMismatch()
        {
            var l = Small();
            Check(new Reassembler(l).Accept(Frame(0, 1, 1, 0, 10, 20, 0, 1, new byte[10]), 0).Status == AcceptStatus.Rejected, "sent != original without compression");
        }

        private static void TokenBucketWorks()
        {
            var b = new TokenBucket(100, 1000, 0);
            Check(b.TryTake(1000, 0), "burst available");
            Check(!b.TryTake(1, 0), "empty");
            Check(b.TryTake(100, 1.0), "refilled after one second");
            Check(!b.TryTake(2000, 100), "never above burst");
        }

        private static void LimitsValidate()
        {
            new WireLimits().Validate();
            bool threw = false;
            try { new WireLimits { FragmentPayloadBytes = 10 }.Validate(); } catch (ArgumentException) { threw = true; }
            Check(threw, "tiny fragment refused");
            threw = false;
            try { new WireLimits { MaxPendingBytesPerPeer = 1024 * 1024 }.Validate(); } catch (ArgumentException) { threw = true; }
            Check(threw, "pending below message size refused");
            var d = new WireLimits();
            Check(d.MaxFragmentCount <= ushort.MaxValue, "default fragment count fits");
        }

        private static void SemVerWorks()
        {
            SemVer v;
            Check(SemVer.TryParse("1.2.3", out v) && v.Major == 1 && v.Minor == 2 && v.Patch == 3, "1.2.3");
            Check(SemVer.TryParse("2.0", out v) && v.ToString() == "2.0.0", "2.0");
            Check(SemVer.TryParse("1.4.0-beta+5", out v) && v.ToString() == "1.4.0", "suffix dropped");
            Check(!SemVer.TryParse("abc", out v), "abc refused");
            Check(SemVer.Parse("1.10.0") > SemVer.Parse("1.9.9"), "numeric order");
            Check(SemVer.Parse("1.0.0") == SemVer.Parse("1.0"), "equal");
        }

        private static ModInfo M(string guid, string version, ModRequirement req, VersionMatch match, string min = null)
        {
            return new ModInfo(guid, guid, SemVer.Parse(version), req, match, min == null ? (SemVer?)null : SemVer.Parse(min));
        }

        private static void CompatPass()
        {
            var s = new[] { M("a", "1.2.0", ModRequirement.EveryoneMustHave, VersionMatch.Minor) };
            var c = new[] { M("a", "1.2.5", ModRequirement.EveryoneMustHave, VersionMatch.Minor) };
            Check(Compatibility.Evaluate(s, c).Count == 0, "patch difference allowed under Minor");
        }

        private static void CompatMissingClient()
        {
            var s = new[] { M("a", "1.0.0", ModRequirement.EveryoneMustHave, VersionMatch.Minor) };
            var p = Compatibility.Evaluate(s, new ModInfo[0]);
            Check(p.Count == 1 && p[0].Message.Contains("required by the server"), "missing on client reported");
        }

        private static void CompatMissingServer()
        {
            var c = new[] { M("a", "1.0.0", ModRequirement.EveryoneMustHave, VersionMatch.Minor) };
            var p = Compatibility.Evaluate(new ModInfo[0], c);
            Check(p.Count == 1 && p[0].Message.Contains("server does not have it"), "missing on server reported");
        }

        private static void CompatDirections()
        {
            var cm = M("a", "1.0.0", ModRequirement.ClientMustHave, VersionMatch.Minor);
            Check(Compatibility.Evaluate(new[] { cm }, new ModInfo[0]).Count == 1, "ClientMustHave: server has, client lacks");
            Check(Compatibility.Evaluate(new ModInfo[0], new[] { cm }).Count == 0, "ClientMustHave: client has, server lacks is fine");
            var sm = M("b", "1.0.0", ModRequirement.ServerMustHave, VersionMatch.Minor);
            Check(Compatibility.Evaluate(new ModInfo[0], new[] { sm }).Count == 1, "ServerMustHave: client has, server lacks");
            Check(Compatibility.Evaluate(new[] { sm }, new ModInfo[0]).Count == 0, "ServerMustHave: server has, client lacks is fine");
        }

        private static void CompatStricter()
        {
            var s = new[] { M("a", "1.2.0", ModRequirement.EveryoneMustHave, VersionMatch.Major) };
            var c = new[] { M("a", "1.3.0", ModRequirement.EveryoneMustHave, VersionMatch.Minor) };
            var p = Compatibility.Evaluate(s, c);
            Check(p.Count == 1 && p[0].Message.Contains("major and minor"), "client's stricter Minor rule wins");
        }

        private static void CompatMinimum()
        {
            var s = new[] { M("a", "1.5.0", ModRequirement.EveryoneMustHave, VersionMatch.Major, "1.4.0") };
            Check(Compatibility.Evaluate(s, new[] { M("a", "1.3.0", ModRequirement.EveryoneMustHave, VersionMatch.Major) }).Count == 1, "client below server minimum");
            Check(Compatibility.Evaluate(s, new[] { M("a", "1.4.0", ModRequirement.EveryoneMustHave, VersionMatch.Major) }).Count == 0, "client at server minimum");
            var s2 = new[] { M("a", "1.2.0", ModRequirement.EveryoneMustHave, VersionMatch.Major) };
            Check(Compatibility.Evaluate(s2, new[] { M("a", "1.6.0", ModRequirement.EveryoneMustHave, VersionMatch.Major, "1.3.0") }).Count == 1, "server below client minimum");
        }

        private static void CompatLoose()
        {
            var s = new[] { M("a", "1.0.0", ModRequirement.NotChecked, VersionMatch.Exact) };
            var c = new[] { M("a", "9.0.0", ModRequirement.NotChecked, VersionMatch.Exact) };
            Check(Compatibility.Evaluate(s, c).Count == 0, "NotChecked on both: ignored");
            var v = M("b", "1.0.0", ModRequirement.VersionCheckOnly, VersionMatch.Major);
            Check(Compatibility.Evaluate(new[] { v }, new ModInfo[0]).Count == 0, "VersionCheckOnly missing is fine");
            Check(Compatibility.Evaluate(new[] { v }, new[] { M("b", "2.0.0", ModRequirement.VersionCheckOnly, VersionMatch.Major) }).Count == 1, "VersionCheckOnly compares when both have it");
        }

        private static void CompatSymmetric()
        {
            var s = new List<ModInfo> { M("a", "1.0.0", ModRequirement.EveryoneMustHave, VersionMatch.Minor), M("b", "2.0.0", ModRequirement.ClientMustHave, VersionMatch.Exact) };
            var c = new List<ModInfo> { M("a", "1.1.0", ModRequirement.EveryoneMustHave, VersionMatch.Minor), M("c", "1.0.0", ModRequirement.ServerMustHave, VersionMatch.Any) };
            var p1 = Compatibility.Evaluate(s, c);
            var p2 = Compatibility.Evaluate(new List<ModInfo>(s), new List<ModInfo>(c));
            Check(p1.Count == 3 && p2.Count == 3, "three problems: a version, b missing, c missing on server (got " + p1.Count + ")");
            for (int i = 0; i < p1.Count; i++) Check(p1[i].Message == p2[i].Message, "same messages");
        }

        private static void CompatMessagesSayWhatToDo()
        {
            // one line per kind, each with the mod, the versions involved and one action for the player.
            var p = Compatibility.Evaluate(new[] { M("Alpha", "1.2.0", ModRequirement.EveryoneMustHave, VersionMatch.Minor) }, new ModInfo[0]);
            Check(p.Count == 1 && p[0].Message == "Alpha 1.2.0 is required by the server but is not installed. Install Alpha 1.2.0 to join.", "missing on client: " + p[0]);
            p = Compatibility.Evaluate(new ModInfo[0], new[] { M("Beta", "2.0.1", ModRequirement.ServerMustHave, VersionMatch.Minor) });
            Check(p.Count == 1 && p[0].Message == "Beta 2.0.1 is installed but the server does not have it. Disable Beta to join this server, or ask the server admin to install it.", "missing on server: " + p[0]);
            p = Compatibility.Evaluate(new[] { M("Gamma", "1.2.0", ModRequirement.EveryoneMustHave, VersionMatch.Minor) }, new[] { M("Gamma", "1.3.0", ModRequirement.EveryoneMustHave, VersionMatch.Minor) });
            Check(p.Count == 1 && p[0].Message == "Gamma: server has 1.2.0, you have 1.3.0 (major and minor version must match). Install Gamma 1.2.0 to join this server.", "version rule: " + p[0]);
            p = Compatibility.Evaluate(new[] { M("Delta", "1.5.0", ModRequirement.EveryoneMustHave, VersionMatch.Major, "1.4.0") }, new[] { M("Delta", "1.3.0", ModRequirement.EveryoneMustHave, VersionMatch.Major) });
            Check(p.Count == 1 && p[0].Message == "Delta: the server needs at least 1.4.0, you have 1.3.0. Update Delta to 1.4.0 or newer.", "server minimum: " + p[0]);
            p = Compatibility.Evaluate(new[] { M("Eps", "1.2.0", ModRequirement.EveryoneMustHave, VersionMatch.Major) }, new[] { M("Eps", "1.6.0", ModRequirement.EveryoneMustHave, VersionMatch.Major, "1.3.0") });
            Check(p.Count == 1 && p[0].Message == "Eps: your version needs a server with at least 1.3.0, the server has 1.2.0. Ask the server admin to update Eps to 1.3.0 or newer.", "client minimum: " + p[0]);
            var h = Compatibility.HandshakeMismatch(SemVer.Parse("0.2.4"), SemVer.Parse("1.0.0"));
            Check(h == "Runeskald: the server has 0.2.4, you have 1.0.0 (they use different join handshakes). Install Runeskald 0.2.4 to join this server.", "handshake: " + h);
            p = Compatibility.Evaluate(new[] { M("Zeta", "1.0.0", ModRequirement.EveryoneMustHave, VersionMatch.Exact) }, new[] { M("Zeta", "1.0.1", ModRequirement.EveryoneMustHave, VersionMatch.Exact) });
            Check(p.Count == 1 && p[0].Message.IndexOf('\n') < 0 && p[0].Message.IndexOf('\r') < 0, "each problem is one line");
        }

        private static void HelloRoundTrip()
        {
            var h = new Hello { HandshakeProtocol = HelloCodec.CurrentProtocol, LibraryVersion = SemVer.Parse("0.1.0") };
            h.Mods.Add(M("example.test", "1.2.3", ModRequirement.ClientMustHave, VersionMatch.Exact, "1.2.0"));
            h.Mods.Add(new ModInfo("example.other", "Other Mod ÆØÅ", SemVer.Parse("0.0.1"), ModRequirement.NotChecked, VersionMatch.Any));
            Hello back; string error;
            Check(HelloCodec.TryRead(HelloCodec.Write(h), out back, out error), "read: " + error);
            Check(back.HandshakeProtocol == h.HandshakeProtocol && back.LibraryVersion == h.LibraryVersion && back.Mods.Count == 2, "header");
            Check(back.Mods[0].Guid == "example.test" && back.Mods[0].MinimumOtherVersion.HasValue && back.Mods[0].MinimumOtherVersion.Value == SemVer.Parse("1.2.0"), "minimum kept");
            Check(back.Mods[1].Name == "Other Mod ÆØÅ" && !back.Mods[1].MinimumOtherVersion.HasValue && back.Mods[1].Requirement == ModRequirement.NotChecked, "unicode name, no minimum");
        }

        private static void HelloBadInput()
        {
            var h = new Hello { HandshakeProtocol = 1, LibraryVersion = SemVer.Parse("0.1.0") };
            h.Mods.Add(M("a", "1.0.0", ModRequirement.EveryoneMustHave, VersionMatch.Minor));
            var data = HelloCodec.Write(h);
            Hello back; string error;
            var cut = new byte[data.Length - 3]; Array.Copy(data, cut, cut.Length);
            Check(!HelloCodec.TryRead(cut, out back, out error), "truncated refused");
            var longer = new byte[data.Length + 1]; Array.Copy(data, longer, data.Length);
            Check(!HelloCodec.TryRead(longer, out back, out error), "trailing byte refused");
            Check(!HelloCodec.TryRead(new byte[0], out back, out error), "empty refused");
            Check(!HelloCodec.TryRead(Random(64, 9), out back, out error), "random bytes refused");
        }

        private static void ConfigRoundTrip()
        {
            var s = new ConfigSnapshot { ModGuid = "example.test", Locked = true };
            s.Values.Add(new ConfigValue("General", "Enabled", "true"));
            s.Values.Add(new ConfigValue("Tuning", "Speed", "1.25"));
            s.Values.Add(new ConfigValue("Text", "Empty", ""));
            var t = new ConfigSnapshot { ModGuid = "example.other", Locked = false };
            List<ConfigSnapshot> back; string error;
            Check(ConfigCodec.TryReadSnapshots(ConfigCodec.WriteSnapshots(new[] { s, t }), out back, out error), "read: " + error);
            Check(back.Count == 2 && back[0].Locked && !back[1].Locked && back[0].Values.Count == 3 && back[1].Values.Count == 0, "structure");
            Check(back[0].Values[1].Section == "Tuning" && back[0].Values[1].Key == "Speed" && back[0].Values[1].Value == "1.25", "value");
            Check(back[0].Values[2].Value == "", "empty value kept");
            string guid; ConfigValue v;
            Check(ConfigCodec.TryReadEdit(ConfigCodec.WriteEdit("example.test", new ConfigValue("A", "B", "C")), out guid, out v, out error), "edit read: " + error);
            Check(guid == "example.test" && v.Section == "A" && v.Key == "B" && v.Value == "C", "edit fields");
        }

        private static void ConfigBadInput()
        {
            var s = new ConfigSnapshot { ModGuid = "g", Locked = true };
            s.Values.Add(new ConfigValue("S", "K", "V"));
            var data = ConfigCodec.WriteSnapshots(new[] { s });
            List<ConfigSnapshot> back; string error;
            var cut = new byte[data.Length - 1]; Array.Copy(data, cut, cut.Length);
            Check(!ConfigCodec.TryReadSnapshots(cut, out back, out error), "truncated refused");
            var longer = new byte[data.Length + 2]; Array.Copy(data, longer, data.Length);
            Check(!ConfigCodec.TryReadSnapshots(longer, out back, out error), "trailing refused");
            string guid; ConfigValue v;
            Check(!ConfigCodec.TryReadEdit(Random(40, 4), out guid, out v, out error), "random edit refused");
        }

        // Measured on a dedicated server whose adminlist.txt held the bare Steam number: the server said admin, the client did not.
        private static void AdminListForms()
        {
            var bare = new List<string> { "76561190000000001" };
            var full = new List<string> { "Steam_76561190000000001" };
            Check(AdminRules.AdminListHas(bare, "Steam", "76561190000000001", "Steam_76561190000000001"), "bare Steam number");
            Check(AdminRules.AdminListHas(full, "Steam", "76561190000000001", "Steam_76561190000000001"), "full Steam id");
            Check(!AdminRules.AdminListHas(bare, "Steam", "76561190000000002", "Steam_76561190000000002"), "another player");
            Check(!AdminRules.AdminListHas(bare, "Xbox", "76561190000000001", "X76561190000000001"), "a bare number is a Steam id only");
            Check(AdminRules.AdminListHas(new List<string> { "X42" }, "Xbox", "42", "X42"), "full id of another platform");
            Check(!AdminRules.AdminListHas(null, "Steam", "1", "Steam_1") && !AdminRules.AdminListHas(bare, "Steam", "", ""), "no list or no id");
        }
    }
}
