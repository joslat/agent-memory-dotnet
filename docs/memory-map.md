# The Memory Map

**Corrections in chat — BUILT and WIRED.** With withdrawal filtering enabled,
an exact correction can omit the activity while keeping the words that
distinguish a namesake. The disputed identity remains unresolved. The
reader keeps the original text if the citation is partial, the activity
is ambiguous or another withdrawal competes with it.

**Strict chat recall — BUILT and WIRED.** In `StrictMultiTenant`, the Neo4j reader restricts
recent and relevant chat to messages with a single matching conversation owner and session.
Focused tests include two owners sharing a session ID, a higher-ranked disputed message,
and historical recall. Session-only APIs and other isolation modes still require dedicated
session IDs. See [owner isolation](getting-started.md#owner-isolation).

**Read-only speech adapter.** The Python wheel supports private profile setup, live embedding and recall checks, optional startup canary recall, and periodic direct embedding requests while serving. A guest or unmapped identity receives no private records. [Configuration and verification](../integrations/agentmemory-mds/README.md)

**Mind convention reader — BUILT / focused native-pack tests; WIRED in DemoBrain; automated qualification passed, human review pending.**
The explicit experimental `MindReader` reads verified E0 composites, validates owned semantic roles,
strict contracts and member versions, and generates deterministic bounded every-turn core/stage text.
It registers no tools, changes no existing prompt, and writes no personal state. Structural validity
does not establish model behaviour or behavioural certification. DemoBrain binds explicit Character-only
profiles and a stateless read-only adviser with actual source/rule validation and a host-owned citation
tool. Existing Swiss v0.1 remains separate. Relationship/evaluator persistence and behavioural
certification are subsequent product gates, not claimed by this reader or its deterministic tests.

**Authenticated pack assets — BUILT / MEASURED in loader tests; WIRED in DemoBrain.**
`LoadedPack.Assets` exposes verified bytes for explicit host application bindings. DemoBrain's
opt-in Swiss Tutor attaches its selected principles every turn and binds host-owned clock/content/
learning tools. Its introductory family has real-model, real-Neo4j and fresh-session acceptance;
this does not implement embedded E2 execution or establish teaching quality or full exam readiness.

**Pack Explorer support — BUILT in source, WIRED in DemoBrain.** Verified derivation, composition
inspection, scoped mount defaults and bounded recall explanations support the desktop Explorer.
Editable copies use [pack-local-state](extensions/pack-local-state.md), transactional protection,
and personal assertion history. Lexical, meaning and traversal reads project the effective local
graph first. Historical local-copy reads without a pinned published revision are declined; local
amendment history is independently available. Applicability routing implements Off/Observe/experimental
On with broad fallback and target-specific activation receipts. **MEASURED:** real-Neo4j lifecycle
controls and a finite synthetic 32-pack target study with no answer regressions, fewer queries and
lower textual-turn p95. This is not production-workload or universal coverage evidence. Default recall remains
exhaustive and activates no local-copy schema or writes.

**Pack removal by id and pack name transfer — BUILT / MEASURED on real Neo4j (integration tests); removal by id WIRED
in DemoBrain, transfer not wired.** A pack whose bundle is lost is removed from what the store holds of its id. A
removed pack id's schema names, closed records and tombstones move to a pack's new id only when an operator asks
(`KnowledgePackImporter.TransferAsync`), in one transaction checked by counts, walk and the new pack's own migration
plan; history is kept. No host offers the transfer yet, and its concurrency with a running import is the operator's
to avoid. [Contract](extensions/modules.md#pack-operation-telemetry-and-failures).

**Identity evidence on later turns — BUILT and WIRED.** When identity is enabled, a quoted statement
converted from a relationship to a fact can use the same guarded subject or object reference as a
plain fact. The optional unresolved-mention record preserves separately stated full names even when
they share a word. Its resolution trace counts why candidates did not produce new records
without recording names or message text. Explicit Neo4j review withdraws unsupported names
from the previous target.
If the writer expands a shared nickname into one candidate's full name, a competing spelling
in the candidate list keeps the reference open for review. The check is limited to candidates
already found. A missing candidate can still hide a conflict.
An explicit introduction such as “another Nadia Perez” in the current source
prevents automatic confirmation of a pending full-name match. The check covers
[a small set of English introductions and direct contrasts](architecture.md)
and can miss other ways of distinguishing people.
It also protects a custom exact-name policy for people.
These checks cover specific ingestion and correction cases. General linking and recall gains remain
unmeasured. See [identity evidence](extensions/identity-evidence.md).

**Uncertain person references — WIRED, opt-in.** A writer may quote a
person’s name inside a question or denial. `DeferUncertainPersonReferences`
checks the current sentence before a pending explicit or implied reference
can confirm that full name. An explicit proposal can remain open. A refused
implicit proposal is dropped. The same check runs before a contextual
model can decide a pending name supplied without a reference. A clear
sentence alone cannot establish that two names refer to one person.
The option also checks for another named actor
performing a simple action in the same message. It can defer a proposed
correction when the preceding sentence disputes who was meant. A writer
reference quoting another candidate’s full name also stays open. The
other person must be in the retrieved candidate set. A stored fact may still
be found by text. A lone pronoun can remain unresolved by this check.
This English-language check does not validate the fact itself. It cannot
override a host policy that already confirmed the person by name.

**Bare person actions · WIRED, opt-in.** `DeferBarePersonActions` can
prevent a contextual decision from attaching a simple action to a person
on the strength of a name alone. It leaves the fact and the candidate
available for review. A genuine repeat may also need review. The option
does not govern explicit writer references or suppress search by text.

**Repeating a relationship to identify a person — BUILT and WIRED, opt-in.**
With `ConfirmPeopleByPriorFact`, a later action may name both people and
the same personal role. An individual occupation such as coach can also
qualify when both people are independently established. This does not
infer a new person from a job title. Both ends of the role and a different action
by the holder must be supported by the original user statement. An
additional full-name reference to the other person must survive
revalidation and identify the same source as the stored role. This
handles a limited set of English subjects with full names. The role can
appear inside paired punctuation or introduce the acting person. When
that description opens the history, the additional forms require both
facts to cite the full message and the later statement to repeat the
directed relationship. Common
modifiers that might have been misread as verbs or objects can stop
qualification. Some ordinary nouns can also be declined. A prior-fact
confirmation cannot authorize an additional fact on replay. The activity
measurements below cover a different way of identifying the actor.

**Using a reminder of an earlier activity — WIRED, opt-in.**
With prior-fact confirmation, a reminder question can refer to an
independently verified earlier action. The next sentence in the same
message must repeat the exact full name and assert a new action. The
reader still needs the supporting fact and introduction. This covers
literal references. It does not resolve pronouns or infer occupations.

**Withholding an unverified activity pair from chat — WIRED, opt-in.**
For a current question about a named person's relative,
`OmitUnverifiedActivityPair` can omit the two competing activity endings
from all visible copies in recent and relevant chat. It requires strict
source verification, both user citations somewhere on the combined page,
agreement across copies and a live check that supports only the relationship.
This can hide useful evidence too. It leaves both stored statements intact
and does not decide which is correct. Requested fact diagnostics expose
`UnverifiedActivityPairOmitted` when the assembler shortens the pair.
When both cited turns still contain the name and activity, the same
policy can flag an unexcerpted pair with `UnverifiedActivityPairVisible`.
The flags describe assembly before any later gate. A missing flag does
not certify the chat. The effect on answer quality in an independent
workload remains unmeasured.

**Recognizing the opposite side of a family role — WIRED, opt-in.**
With prior-fact confirmation and the full-name scan,
`ConfirmPeopleByReciprocalRole` can link a new activity when the actor
names the other person in a short English family description. The earlier
role and activity, both identities and the second reference must still be
supported. A competing holder or conflicting reverse fact blocks the match.
The reader can recheck that evidence with `VerifyPersonActionSources`.
Integration tests cover this path. Its effect on general identity recall
and final answer quality remains unmeasured.

**Preserving the source of a repeated activity — WIRED, opt-in.**
With `PreserveRepeatedRoles` and `ConfirmPeopleByPriorFact`, a plain
statement naming both people and their role can repeat an action without
replacing its earlier bound citation. The new observation can still be
pending. A skipped fact gives no evidence that the speakers meant the
same person. With `DeferUncertainPersonReferences`, the check also
covers pending full-name observations. If a namesake does the same
thing, the earlier citation survives. The new message and decision
remain available, but the shared key holds only one fact.

**Repeating a role while adding an activity — WIRED, opt-in.**
With `PreserveRepeatedRoles` and `ConfirmPeopleByPriorFact`, a writer can
repeat the exact relationship and report the holder's new activity from
the same statement. The original source remains attached to the role.
The later decision records the repeat without earning another mention or
increasing the role's confidence. This covers a single, fully quoted
statement and an independently supported introduction. Two quotes can
cover the statement when they share exactly one occurrence of the full
name in a possessive role description. The verified repeat keeps both
ranges, including on retry and connected recall. The repeated role
cannot establish the original relationship or grant another binding.
With identity-evidence v8, deleting that activity leaves its repeat
receipt available for the same owner and message. A shorter retry cannot
recreate it through this ingestion path. For earlier receipts the
migration requires a surviving subject binding.

With the same options a competing statement can be retained separately
when the source is confirmed and the new actor is pending or separate.
For a recognized collision with an existing relationship, a missing or
partial quote outside that verified overlap prevents both writes. The original source
survives and the new activity needs a corrected submission.
The earlier citation remains intact. A live competing assertion blocks a
verified answer through the original role. It stays out of ordinary and
period relationship results. The two operations can quote the whole
message or share one full name in a verified possessive statement. A new
activity stays separate while the holder is uncertain. An unfamiliar role
word can protect an exact existing triple in a fully quoted simple
possessive, without making the holder eligible for a merge.
General search and chat can still show the wording.
Independent quality after this change is unmeasured.

**Repeat mentions qualified by a prior action — MEASURED on scripted writes, opt-in.**
`ConfirmPeopleByPriorFact` can link one pending person to an existing identity
even with read-only conversation alongside the single target message at
the introduction, the return or both,
when the user explicitly repeats an independently filed action in a qualifying
clause. The store checks the two messages and the earlier subject binding at
commit. If the earlier message introduces a relationship, either sentence
can come first. A single statement may also give both the role and the
activity to the same named person. The store checks the relationship
and its two bindings. The new action can then be reached through the role.
If another live entity type shares either name, the store defers the
assignment and refuses to reuse a previous automatic decision. A separate
owner's records and retired names do not block it.
This covers narrow English statements. Bare names, paraphrases and
ambiguous matches may still need review. A later change to the supporting
fact blocks new reliance on that receipt without reversing the earlier link.
On 40 independent synthetic histories with fixed writer operations, correct
links and connected pairs in a fresh session both rose from 0 to 6 of 16
genuine repeats. No new links appeared in 24 ambiguous or negative cases.
All six gains survived withdrawal and restatement in a fresh session. In
the original conversation all 16 still exposed the old wording. This test
measured the formatted input to the reader, without generating answers.
In a different set of 24 histories, before the introduction checks changed,
the same option linked none of 16 genuine repeats. With the two-sentence
checks in place, a separate comparison still linked none of 24 genuine
repeats. All had a candidate but none of the follow-up statements were
recognized. The later single-sentence and apposition changes have only
development evidence. No general rate is known.

**BUILT and WIRED** · `PreservePriorFactOnAgreement` lets an owner-only
writer retain independent evidence for a new activity even when the
contextual adjudicator already selected the person. Both statements must
be cited in full and the same named role must be verified independently.
This can restore a related activity in ranked recall and a grouped answer.
Coverage of different wording and reliability of a real adjudicator remain
unmeasured. The option does not change how a bare name is judged.

**Distinct people named only in facts — BUILT and WIRED, opt-in.**
`RetainDistinctPersonMentions` can preserve an explicit distinction from a
quoted fact as a pending observation. It can stop a later update from joining
the only previously known person of that name. It cannot infer which person
the update belongs to. Unrecognized wording can still leave no proposal.
General impact on linking and recall is unmeasured.

**Activity in a named relative clause — BUILT and WIRED, opt-in.**
`ConfirmPeopleByRelativeClause` can file an activity from “Mina Ward,
who paints murals, is the cousin of Joel Frost.” Both names and the
relationship must already have independent support. The writer must
supply the literal activity. With additive recall, an immediately
following explicit addition can bring both activities into the same
answer. If the gate declines that pair, optional chat excerpts preserve
the relationship. With strict writer corrections an explicit, separate
correction can replace a single previous activity. Current owner-only
recall needs withdrawal omission enabled to hide the retired clause.
Pronoun resolution remains outside this path. General coverage and
accuracy are unmeasured.

**An explicit reference to the same relative — BUILT and WIRED, opt-in.**
`ConfirmPeopleByPreviousRole` can verify an explicit return such as
“that same daughter” with a full name and a literal activity. Repeated
ordinary spaces between the verb and object now survive verification,
replacement and omission of a withdrawn activity in both chat sections.
The archive keeps the original spacing. The preceding user message
must establish both people, their relationship
and an independent activity. With `ConfirmPeopleByFamilyDeclaration` a
standalone declaration with both original bindings also qualifies for
a new activity. It may introduce a named relative using “a” or “an”.
The return must still identify the actor. For example, “the aunt I just
mentioned” next to her full name can refer back to the preceding message.
Competing live relatives block this path.
An explicit return to the same named relationship in the next message
can also qualify a fully named actor. This includes a speaker explicitly
identifying the named relative they just mentioned before giving the
actor's full name and activity. This inference requires both
confirmations to remain live. It cannot detect an unannounced switch
to an unknown namesake. An ordinary topic change is insufficient.
When role-based writer corrections are enabled as well,
an intervening activity naming both people can support an explicit
withdrawal of the old value followed by the same named relative and
role. A correction can instead name the full relationship and then
state the actor and replacement activity. In this case the preceding
action can identify the actor as the same named relative through a
verified declaration. The final message must independently confirm the
other person by full name. The store must find the
sole preceding action independently before accepting the target.
With strict explicit corrections, a user who names the actor and
contrasts the new object with the old one can omit the relationship
when the previous activity named both people. This requires one
eligible relationship and three consecutive user messages. An assistant
reply in the middle prevents this inference. The user's retraction
retains the old object's wording in chat while the replacement is live.
After a later withdrawal, filtering can remove the entire contrast
from both recalled copies. This requires the sole original claim,
its subject binding and an intact quotation. Raw chat remains intact.
The update still needs its own approval. Scripted inputs exercise
these paths. Live writer accuracy remains unknown. These are narrow
English constructions for adjacent messages. They cannot resolve a pronoun, a bare role or a
reference across conversations. Ordinary search and raw chat can still
surface unverified wording.

**Filing a new role holder — BUILT and WIRED, opt-in.** With
`IdentityResolutionOptions.ObserveQuotedRoleHolders`, a single quoted
statement can supply a missing person for the role object and the subject
of up to four coordinated actions, with all actions supported by the same
literal assertion.
The source must be new unless `ObserveRoleHoldersForConfirmedSources` also
allows an independently confirmed person with earlier bound evidence.
Broader filing can add irrelevant details on other questions. Only a small set of
English constructions qualifies, including a named relative followed by a
“who” clause and coordinated statements with the same actor. Both
“A’s sister is B, who …” and “The sister of A is B, who …” can support
the original observation and a subsequent check of that evidence. The option
cannot establish a repeat or settle an ambiguous name by itself.
Recognized institution names, a live non-person spelling in the same
owner's graph, or an explicit alternative inside a single reported action
can block the inferred person. These checks do not remove the writer's
facts or guarantee that ordinary search will omit them.
See [eligibility and costs](architecture.md).

**First family introduction — BUILT and WIRED, opt-in.** With
`ObserveQuotedFamilyIntroductions`, the store-aware writer can omit one
or both names from the entity list if a single quoted statement supplies a
family relationship and the named relative's literal action. Both people
must be new to the owner. The first description can introduce one of
several relatives by name. Only a separate, definite reference can use
that description to support a return. Controlled Neo4j checks cover initial bindings,
a later independently qualified return, direct and related answers and
withdrawal of the former activity. The tests supply writer responses and
an explicit replacement. Live writer omission frequency, automatic correction
filing frequency and independent end-to-end gains remain unmeasured.

**Explicit corrections — BUILT and WIRED, opt-in.** With same-subject
checks and bitemporal changes, `RequireExplicitSubjectCorrections`
lets Neo4j keep a previous activity when the source of a writer-named
correction contains no supported withdrawal. Two facts can remain
current on the same person even if the judge approved a correction.
For a single newly stored fact with a directory-confirmed subject, the
writer can skip the vote when the saved source has no correction lead.
Retries and mixed batches retain their existing handling.
This can preserve an obsolete fact when a speaker corrects it implicitly.
An explicit correction recognized in the new fact's own source can
also block an erroneous temporal change. This does not prevent the
writer from offering or filing an unsupported claim. Unrecognized
wording can still allow a mistaken change. Live frequency and
independent answer quality are unmeasured.

**BUILT and WIRED** · With strict subject corrections, a built-in
writer operation replacing a relationship together with its matching
fact needs both votes and both identity projections. The store changes
both previous records in one statement. Legacy connections, ambiguous
targets and statements with extra qualifiers can stay open for review.
This protects a paired replacement. It does not prevent a writer from
filing an unsupported new assertion or govern independent proposals.

With role qualification enabled, a writer correction for a fully quoted
family assertion with an explicit “also” can identify the actor while
keeping both activities active. The receipt protects the original
target on retry. Identity-aware ingestion checks the original decision
even after the added fact and its binding have been deleted. This needs
the recorded source or a surviving binding to find an older receipt.
Strict recall verifies the previous activity and both
name references again. This adds database work and covers one narrow
form of explicit addition. It does not interpret implicit updates.

**Private evidence in the public service.** Owner-only relationship
proofs require private candidates and sources. A normal tenant read
can include shared rows, so finding the person in the candidate list
does not guarantee a link. With `UseOwnerOnlyConversationEvidence` the
built-in pipeline checks stored `ConversationTurn` inputs against the
authorized owner's conversation before extraction. It can file a later
activity under the original person and retrieve it through a relationship.
Ambiguous candidates can still leave the activity pending.

**Standalone family declarations — BUILT and WIRED, opt-in.** With
`ConfirmPeopleByFamilyDeclaration` and prior-fact confirmation, a
relationship filed at both original people can support a later named
action and its correction even if no activity accompanied the introduction.
By default the writer supplies the exact relationship, the later activity and
whole-message citations. Normally the writer must also supply both
original person entries. With `ObserveQuotedFamilyDeclarations` a single
fully quoted relationship can supply either or both omitted entries for
two new people. Controlled Neo4j tests follow each recovered pair into
an independently supported return, a correction and the rendered prompt.
This cannot resolve an existing name by spelling. The frequency of such
omissions in live writer output is unknown. Strict current action recall
rechecks the evidence, including a later full-name confirmation when
one was required. Revoking that confirmation withholds the dependent
activity without withdrawing independent statements.

**BUILT and WIRED, tested on controlled turns.** A separate opt-in
can read a complete family declaration locally before asking the
built-in writer. It can create both people and file the relationship
when the chat model would omit all three. Two existing names, a changed
source or a rival claim can prevent the write. A complete answer still
depends on recognizing the same people later, resolving corrections
and filtering stale chat. There is no independent quality estimate for
this path.

With the local reader and uncertain-reference deferral enabled, a
writer's proposed family fact can also be refused when the original
user statement questions, denies or retracts it. Controlled tests
include a shortened quote that omits the denial. A confirmation of
the same relationship by ID can also be refused before its weight
increases. Raw testimony stays available. This check covers named
pairs in one sentence, including an internal hyphen or apostrophe in
either name. This veto does not add aliases or authorize a join.
A surviving role can still be wrong.

With previous-role confirmation and role-qualified corrections, a user
can explicitly return to both named people, state an activity, then
withdraw its exact object in the next message. Controlled tests cover
both direct and connected answers with two fact slots, including chat.
An implicit role in the intervening statement cannot support this update.
Ordinary ranking, unbound pronouns, live writer
accuracy and independent generalization are outside these checks.

**Filing a replacement — BUILT and WIRED, opt-in.** With
`QualifyWriterReplacementsByRole`, independent role evidence can support a
person even when the writer names a fact to correct or change. Controlled
Neo4j checks exercise both direct and related answers with chat and search
disabled, the current prompt, refused updates, conflicting writes and retries.
Corrections can leave the chat excerpt while the complete message stays in
storage. Real changes preserve the earlier conversation as history. These
checks supply the writer operations and judge decisions. The rate at which
a live writer supplies a correct operation and quote is unknown.

A separate correction announcement can precede the full name,
relationship and action. This form can withdraw only a fact from the
immediately preceding message in the same conversation and session.
An independent pronoun or bare name cannot establish the link.
If the speaker corrects what someone does, the verb can restrict a new
statement that separately names both relatives and the actor. A mismatch
blocks this path. Declining to retire the older fact can leave two claims
in storage and the older statement in chat.
With a separately confirmed identity and these options enabled, the
same verb restriction and message order apply to bare named assertions.

A marked correction can repeat the original activity to identify a person
by full name. The original statement must still establish the activity
and relationship together. An alternative activity, the fact being
corrected or a bare repeated name cannot supply that evidence.
An earlier or simultaneous writer revision cannot close a newer fact
on this path. Strict source verification can also withhold a corrected
activity after a new competing name or role appears. Raw conversation
can still mention it.

When reciprocal confirmation is also enabled, a marked correction can
identify the returning person through the other end of the family role.
Both references need independent support. In current recall, withdrawal
omission can keep the reminder or relationship description while dropping
the obsolete activity from recent and relevant messages.

**One supported person action — BUILT and WIRED, opt-in.** For narrow
present-action questions, `PersonActionOnly` can add a single current detail
or a verified role and detail together. A question can end in a present
time phrase such as “now”. If search supplies just one side of a
verified pair, the reader can add the missing role or activity without
repeating the ranked fact or removing other hits. The addition must
fit both the character budget and `MaxFacts`. A change to the relationship
evidence observed in the final binding read prevents adding the action.
So does a recognized withdrawal filed separately under the same owner
and a known spelling of either person. Competing claims for the same
role or action can block the addition even without a verified binding.
A change to either person's known names or a fact expiring during the
read can also prevent the addition. The check can suppress a valid
answer. A fact already returned by search can still appear.
When the reader cannot verify an answer, it skips person enrichment.
It cannot remove unrelated search results or
obsolete conversation history. See [eligibility and costs](architecture.md).

**Keeping a connected answer together — BUILT and WIRED, opt-in.**
`MemoryGateOptions.JudgeVerifiedPersonAnswers` lets the gate ask one
relevance question about a verified relationship and its activities.
Each fact keeps its own slot. A direct question still asks about the
individual activity. Scripted decisions with Neo4j demonstrated both
the split under individual selection and the joint selection behaviour.
With a verified group on the page, the gate and optional compound planner
read the current question separately from a joined retrieval query.
Scripted decisions exercise both acceptance and rejection with earlier
questions about the same person.
Live source verification also rechecks the approved facts after the vote.
A stored invalidation of either member during judgment removes both from
selected facts. The gate rechecks both names, the same relationship and
the supporting activities. A new namesake, competing role or separately
recorded withdrawal can veto the answer. This check leaves chat copies
alone and covers only conflicts the lookup recognizes.
Live model quality and latency remain unmeasured. Projected recall
and downstream formatting policies stay separate.

**Cited activity in recalled chat · BUILT and WIRED, opt-in.**
By default a rejected activity may still appear in chat. With joint
judging, live source checks and `MemoryGateOptions.OmitRejectedPersonActivity`,
an explicit rejection of one verified pair can excerpt the activity
from its exact, fully quoted user statement in recent and relevant
messages. This includes a single literal “who” clause followed by the
verified relationship. With previous-role confirmation, a verified
“same” reference before or after the name can also keep its subject
while a rejected action is omitted. A focused addition can also be excerpted after a joint refusal
when both single-statement citations agree with the verified activities
and their order. A broader answer remains outside this rule.
The judge's conversation and candidate text stay unchanged. A scripted
Neo4j test checks the rendered prompt and unchanged stored history.
Other turns, paraphrases and independently supplied history can still
repeat the answer. An incorrect rejection can also hide useful evidence.

**Live evidence for person actions · BUILT and WIRED, opt-in.**
`VerifyPersonActionSources` rechecks a selected activity's identity
evidence even when a narrow question retrieves just that action.
In current person action recall it can also recognize an embedded
object question and a request for the kinds of things a person acts
on. This requires the full subject and a matching current activity.
It cannot infer a missing link from the question.
With no ranked facts and a full person page, a specific action question
can recover an older bound role. Both the role and activity must still
be verified and fit together. A crowded page cannot justify a choice
between relatives. More than 64 outgoing subject bindings blocks the
lookup of a hidden role.
With an empty ranked page the same opt-in checks can restrict a new
graph answer to a literal noun. “Which clocks” can find “wall clocks”.
If only the relationship or matching activity ranks, a role question
can add the missing half when both are verified and fit. The noun alone
cannot resolve a person or choose one of two competing answers.
This also works when the question ends in a simple present-time
qualifier such as “now”. It still requires a verified current fact.
Matching a whole final word is limited to simple objects. It does not
establish a broader category. With the opt-in pair check it can help
restore the missing relationship on a two-activity page. Existing
ranked hits can still include items outside the requested category.
On an explicit English role question, the check also covers simple
activities under shared full names that ranked without the relationship.
It can withhold an activity with a pending subject even if the verb
was not recognized. It cannot resolve the pending identity or decide
whether a different, independently supported person answers the question.
For recognized family questions with a specific verb, a stored relationship
that did not rank can veto a matching activity. Both identities must still
have current evidence, and the activity must belong to the same person.
This only checks existing claims. An absent relationship supplies no veto,
and the reader cannot reconstruct a missing answer from names alone.
An edit to the introduction can invalidate an otherwise current answer.
This does not prevent stale wording in message history. Whole-source
checks can also withhold a valid answer after a harmless edit.

**Action evidence after review · BUILT and WIRED, opt-in.**
`VerifyReviewedPersonActions` checks the statement behind an action
after a reviewer identifies the actor. A short description can separate
the name and action. The grouped reader also checks a full ranked page.
It can keep a reviewed activity extracted with earlier read-only turns
when the single target statement independently supports the activity.
This narrow English check can omit genuine claims. It cannot resolve
unreviewed names or remove old wording from chat history.

With family declarations also enabled, a broad question about a relative
can retrieve one independently verified activity even when the introduction
contained just the relationship. The later claim must have its own live
source and a confirmed actor. The reader rechecks the role and activity
together. This does not establish the identity of a pending mention.

For a directory-confirmed activity, the strict correction reader can use
the verb in the new sentence after an explicit correction label. It
requires the actual correction link, exact consecutive sources and the
same person. This covers a single activity reached through a standalone
family declaration as well. A refusal alone leaves the
earlier claim live and cannot qualify as a correction. Unresolved claims can still appear together in conversation text.

**Other ranked activities · BUILT and WIRED, opt-in.** A focused
full-name question also checks simple, differently worded actions by
that name under the same live source options. When a second activity
fails its own check, the reader can retain a ranked answer from the
original introduction, directly or through its ranked relationship.
It leaves the stored claim in place. A supported but irrelevant hit
can still rank first.

**Conflicting activities · BUILT and WIRED, opt-in.** For a direct
question the same verification can withhold a single activity when
the owner's current graph contains an explicit denial with matching
name, action and object. This includes denials without a person link
or citation. A question naming an object can trigger the same check
on a ranked fact. A namesake can cause a missed answer. Only a few English
predicate forms are covered. This check leaves facts and chat intact.

**Directory-confirmed actions · BUILT and WIRED, opt-in.** The same
check can recover a later activity under a named relationship using
a verified key supplied by the application. The original decision,
current key and quoted assertion must agree. A denial or another
person's action can be withheld even if search ranked the fact.
This is limited to supported English statements. It does not infer a
directory key, join an unresolved actor or screen the conversation.

**Completing a ranked pair · BUILT and WIRED, opt-in.**
`CompleteRankedPersonPair` can exchange a second activity by the same
person for the relationship needed to explain a selected action. It
requires the complete activity evidence and current source checks. It
cannot supply missing identity evidence or fit two facts into one slot.
With additive activity recall enabled, it can also use a slot that live
source checks have just freed on a page of the holder's activities.
The requested activity must already have a unique proof. The relationship
and the surviving citations are checked again. An independent activity
has its own vote even if it shares the source of the relationship.
Controlled Neo4j tests cover two and three slots, including withdrawal
during a vote. This case assumes a correct identity decision.
With family declarations enabled, both this option and
`PrioritizeVerifiedPersonAction` can verify a pair of separately
filed activities against an earlier relationship statement. A controlled
Neo4j test exercises two ranking orders for the same two activities.
This tests selection given correct filings. It does not measure how
often a writer recognizes a returning person.

**Checking ranked actions — BUILT and WIRED, opt-in.** With
`VerifyRankedPersonActions` and the related action path enabled, the reader
can withhold a matching activity when search found both facts independently
and the graph cannot verify the pair. It recognizes a unique stored alias
for the source and checks a pair that survives truncation. It can miss valid
answers and cannot repair incorrect assignments or old conversation text.
The activity must name the holder using the spelling in the role.
If only activities rank, the reader can still withhold a matching action
when the stored relationship identifies a name shared by multiple people.
An activity from the original introduction can stay if both facts
still identify the same person in the same complete statement.
This depends on finding the relationship and the conflict within the
owner's lookup limits.
For recognized relationships between two full names, a question about the
role or holder also triggers a Neo4j check on the relationship itself.
An unresolved endpoint or lost source can withhold the role and an answer
that depends on it. This does not restore an earlier source replaced by
a later write or decide whether competing people are the same person.
The same check covers ranked activities under that holder's name. Each
needs a current subject with its own evidence even when its verb differs
from the question. This check depends on the relationship appearing in search.
The original target text for each binding must still match its current
message in full. An edit that leaves the old quote intact can therefore
remove a ranked hit. Historical decisions without that text can lose
coverage. Ordinary messages are unchanged.
If a second activity by the same person ranks alongside the answer, a
successful check of the complete group keeps both activities in place.
A named role with an adjacent activity inside a longer request can
trigger verification of ranked results without allowing expansion.
When the question names a ranked role without an adjacent verb, a
shared holder name can still cause ambiguous activities to be withheld.
With verification enabled a complete request for a specific activity
can also use the verified relationship and answer together.
For a direct question giving a full name and specific activity, the
reader can also withhold a matching ranked claim when its assignment
is unresolved. This includes a single ranked hit. With Neo4j a unique
direct hit must also retain its original user statement, even without
a ranked relationship. A changed target or a missing original can
withhold a valid answer. An adjacent activity
can trigger verification in a conversational request even when its
wording cannot trigger an expansion. Messages and the
review queue are unchanged.
When a ranked relationship names the holder, accent differences or
extra horizontal spaces in a question can still trigger the ambiguity
check. That check can only withhold a disputed activity.
For a direct request, a verb after a modifier, a direct infinitive or a
short follow-up with a pronoun can trigger a namesake check. A matching
word in an unrelated object or another person's clause is insufficient
on its own. This can withhold a disputed activity. It cannot establish
who performed it.

**Prioritizing a named activity — BUILT and WIRED, opt-in.** With
`PrioritizeVerifiedPersonAction` and ranked action verification, a current
answer may take a slot occupied by a different activity of the same person.
This requires a provable introduction through a personal relationship,
current bindings, original user statements and a specific request. The
question can use the full name or a relationship already in the ranked
results. The latter requires space for both the role and the activity.
If the complete check for a named person fails, the requested hit can
be withheld even if a subject binding remains. Other people's facts
and the messages stay in place. It cannot fill a
missing binding or guarantee that the entire context is relevant.

**Explicit additions — BUILT and WIRED, opt-in.** With strict live source
checks and related activities enabled, `IncludeAdditivePersonActions` can
return both objects when a user explicitly adds a second activity using
“also” on the next turn. Each action can cite the original introduction
by name and role. After a standalone family declaration, two exact
statements that name the person can also qualify when reviewed action
checks are enabled and each has an independent current directory match.
The relationship and both activities must fit together.
When a judge explicitly rejects that group, the optional excerpt check
can also shorten both full-name statements in retained chat. Both
originals remain stored.
A literal object restriction on a question with no ranked hits can
return the set when both activities satisfy that restriction. There is
no inference of category membership or partial selection from this set.
A broad question also requires room for any activity in the introduction.
On a full three-fact page, `CompleteRankedPersonPair` can exchange one
other verified activity by that person for the missing relationship or answer.
With `CompleteRankedPersonPair`
also enabled, a two-slot role question about a specific object type can
withhold two competing activities even when the role did not rank.
This does not resolve implicit
changes, modify filing or remove messages from the chat. General gains
are unmeasured.

**Broad activity questions — BUILT and WIRED, opt-in.** For a question about
what a relative does, `IncludeRelatedActivities` can add a complete group
of current activities. It requires an unambiguous relationship, exact user
statements and room for every activity. A later statement needs explicit
identity confirmation, or its own verified reference to the original
introduction. The automatic path supports up to seven later messages,
all independently confirmed against the original role and activity.
One incomplete proof prevents adding the group. A role or activity already selected
by search can contribute once the whole group is independently verified.
The reader skips broad expansion if removing “currently” could shorten
the name after “of”. Unverified writer references, unrelated search hits and unsupported wording can leave the question
unanswered. General coverage is unmeasured.

**Selecting a named person's details — BUILT and WIRED, opt-in.** With
`FocusPersonDetails` enabled, a simple present action question can omit unrelated
details supplied by person enrichment. The original search results stay in place.
The option deals with a single named subject. Paraphrases and questions with no
supported answer can still bring back unrelated facts. General impact is unmeasured.

**Following a named person's role — BUILT and WIRED, opt-in.** For a simple question about
someone's mentor, for example, live recall can use a visible role fact and two verified
endpoint bindings to reach the mentor's own facts. Set `PersonDetails = true` and
`MaxRelatedPersonFacts` from 1 to 8. This route needs the role recorded as a directed fact.
An edge alone, a shared name or an unconfirmed suggestion cannot supply the answer.
The controlled integration test covers a correction. Sampled recall spans expose a
[route outcome](architecture.md) without names or question text. With
`FocusRelatedPersonFacts` enabled, a question's verb narrows the related facts before
the limit applies. A vocabulary match alone cannot authorize a hop. The filter can miss
paraphrases, and direct items can still include unrelated facts. General recall impact is unmeasured.

**Writer replacement by subject — BUILT.** When enabled, the Neo4j writer
path requires a current, independently resolved subject on each side of an
approved fact replacement. An uncertain update can leave two competing facts
available to recall. The check neither identifies an ambiguous speaker nor
chooses a person for a later question. Broad recall impact is unmeasured.

**Withdrawals naming an object · BUILT and WIRED, opt-in.** For a person
identified independently, role-qualified replacement checks can preserve
the old fact when the speaker withdrew a different value, changed topics
or denied the proposed new activity. This protects the earlier record for
two recognized English forms. It does not validate every new assertion
or prevent the writer from storing a separate disputed fact.

**Pending correction subjects · BUILT and WIRED, opt-in.** For a single
owned correction the .NET host can avoid the update judgment when the
new fact's subject binding remains pending. Both facts can remain visible.
The persistence outcome tells the host when to review identity. This
does not improve linking, approve a correction or remove stale context.

**Withdrawn user statements — BUILT.** In owner-only current Neo4j recall,
`OmitWithdrawnStatements` can replace a single literal withdrawn assertion
with `[…]` while preserving the other sentences. For a corrected activity
filed alone, the original person observation can protect a short
description or an introductory reference from removal. The reader
also handles a message
with two linked facts when the reader can match each to a separate
sentence and verify that the other fact is current. A single withdrawn
action can leave a verbatim prefix describing its subject, including
a still-current role supported by that same sentence. Two quotes can
support this excerpt when they cover the sentence and overlap exactly
on the name of the person who performed the activity. When both quotes
cover the complete message, one independent role sentence and one
activity sentence repeating the holder's full name can be checked in
either order. The reader can omit either withdrawn sentence. If only the
activity is filed on this message, its exact full quote can also let the
reader omit that activity and keep the independent role sentence as chat.
This does not establish a link or confirm the role. With repeated-role
preservation enabled, a disputed holder can also keep its verbatim
description when both original decisions and the separate activity binding
still support the same literal statement. Ranked person verification can
withhold the disputed relationship even when the relationship word is
unfamiliar. Ambiguous wording can still leave the original text visible.
The option defaults
to off. It covers recent and relevant message copies. Original records,
historical reads, independently supplied chat history and other context
sections remain intact. Rewordings and ambiguous provenance can still
surface obsolete text. This feature offers no erasure guarantee.

**Space for a connected answer — BUILT.** With `PrioritizeRelatedPair`, a
fact-only lookup can prefer a verified role and its single requested detail
over unrelated additions about the source when both fit. This needs a focused
relationship lookup, no original search hits and a bounded oldest-first budget.
The switch is off by default. General recall impact is unmeasured.

**Same-name role holders — BUILT.** In an isolated fact context, the optional
`ResolveRelatedByBinding` read can distinguish people with the same full spelling
when the relationship and a separately confirmed detail identify the same person.
It cannot establish a missing relationship or confirm an open proposal. It adds
no identity or fact to the graph. General recall impact is unmeasured.

**Contested names — BUILT.** The optional question resolver skips a shared name
when the second read returns missing or duplicate holder records. This prevents a
partial response from making one person look like the only match.

**Repeated facts — BUILT.** When a write replaces the source of a fact, identity-aware
reads in Neo4j ignore bindings supported only by earlier messages. A freshly verified
repeat can still supply the role or its detail. The earlier bindings remain available
for review. A fact can still appear independently through text or semantic search.

**Nickname attribution — BUILT.** In the identity-aware writer, two person observations
can combine when the source explicitly assigns a nickname to one holder. A shared
nickname stays separate. This does not resolve an unsupported short name in a later turn.

**Calendar identity integrity — BUILT; focused verification passed.** Recognised calendar literals
are kept out of approximate name matching. Complete supported dates compare by calendar components;
incomplete or invalid values remain separate, and canonical entity names cannot replace their fact
literals. Core compiled for net10.0 and 106 focused cases passed after the red regression. Full-suite,
supported-framework and live persistence acceptance remain open. This correction does not implement
the complete [evidence-based identity design](evidence-based-identity-design.md).

A reference for what agent memory is, what a memory system has to decide that a store does not, and
**exactly** which of those decisions AgentMemory makes today.

**2.0 API graduation:** the selected writer, ordinary gate and Recommended composition now have
stable contracts. This adds no new memory capability or measured accuracy result. Compound planning
remains experimental and off. See [migration](migration-2.0.md) for host defaults and compatibility.

**Module resolution primitives - BUILT.** The experimental SDK validates version/range syntax and
owned identifiers and shares internal dependency ordering with built-in schema extensions. Strict bounded manifest wire parsing and typed declarations are also built. Pure profile parsing/reconciliation is built: explicit modules, version/store/provider bindings,
configuration section paths and profile byte hashes. Explicit CLI migration composition is built; runtime DI composition, option binding,
explicit module reads/views are implemented; activation remains unimplemented.
Local semantic validation now checks ontology ownership, constraints, references and typed views;
The pure complete-set resolver now freezes declarations and checks dependency targets, ranges,
cycles, schema namespaces and explicit feature inputs. It does not prove actual host registrations
or grant activation permission. Generated index/constraint collision checks and editor schemas are
built. The separate held Neo4j module adapter now derives DDL definitions with stable keys and
normalized hashes; additive script lint is shared with the storage adapter. Explicit database planning/application and ownership/recovery are built; transactional record writes are implemented, and explicit scoped reads/shared views are implemented. Schema descriptors themselves perform no database work.
Metadata-only assembly discovery is built: it checks the single bounded manifest and informational
version without loading implementation code. It does not establish publisher trust. These primitives
add no retrieval, extraction or module activation to existing hosts.

**Module host capability checks - BUILT, explicit API.** Actual registrations and effective reminder
options are checked per store/key by `ModuleHostProfileResolver`; Neo4j schema support requires a
module store and runner. Tested with actual DI compositions, including NAMS refusal. This is not a
live connectivity test, automatic runtime activation or a model-quality measurement. Existing hosts
perform no additional work unless this API is called. See [module checks](extensions/modules.md#effective-host-capability-checks).

**Module adapter seams - BUILT / WIRED.** Protected admission/rendering and provider-ID lookup
support derived adapters without friend access. Module retrieval uses the last user question;
trailing assistant/tool messages cannot replace it. ID lookup does not establish persisted provenance.
These methods do not implement the module record store or runtime loading platform.

**Retrieval composition — BUILT / WIRED.** Recommended disables automatic query splitting;
Conversational is unchanged and explicit subqueries remain supported. General MCP can configure
the gate through `AgentMemory:RetrievalRouter`; coding mode can select the similarity floor
independently of its storage judge. A provider key alone does not install a retrieval judge.
These configuration paths do not establish deployed-client interoperability or new accuracy gains.

The store-aware writer removes the prompt's `fact: "subject | predicate | object"` wrapper
when a model copies it into a complete fact. This is a format repair, not a semantic quality
improvement or a migration of existing data; legitimate field quotes remain intact.
Its retention prompt distinguishes a personal aspiration from excitement or praise alone,
and asks for wishes to remain wishes rather than invented actions or firm commitments.
This instruction does not guarantee every goal will be retained by the model.
Relationship-shaped replacements of facts remain facts, retaining their closing targets without
requiring separate entity endpoints. Distinct named closing proposals survive deduplication even
when they share replacement text; each still requires the update judge's approval.
Model omissions remain possible, including personal context implied by a reaction or abstract
value statement. A valid negative closing verdict can leave an obsolete memory live alongside
its replacement; it is not retried as a provider failure or silently overridden.

**Judge failure handling — BUILT / WIRED.** Missing configured credentials skip transport; invalid
probabilities fail the call. Deterministic tests cover the surviving retrieval judge, credential
recovery and named-only storage fallback without retrying valid negative verdicts. This validates
protocol/fallback behavior, not model quality or live provider availability.

**Recommended Agent Framework migration — BUILT / WIRED, not a new quality measurement.**
The adapter's explicit `ApplyRecommended()` preset stops requesting deferred question turns, keeping
ordinary turns separate for the single-turn writer. Inline and queued dispatch are tested, including
explicit overrides. Writer/judge registration remains the host's responsibility; existing
Conversational configurations are unchanged. See [composition](getting-started.md#46-the-recommended-preset).

**Coding service - BUILT / WIRED, with bounded real-client acceptance.** Explicit
`--coding-config` adds project-bound HTTP/MCP, a bounded writer queue, caller-asserted provenance
and non-destructive history/forgetting. Actual Claude/Codex paired hooks and Copilot explicit MCP
writes ran through Bitdeer and disposable Neo4j; VS Code Local write/new-chat profile/recall also
ran in the editor. These synthetic examples establish interoperability, not a coding-quality
benchmark. The [versioned capability matrix](coding-clients.md) preserves counts, tested versions,
failed assertions and attribution limits. Copilot/VS Code automatic completion capture remains
unsupported; an instruction to invoke MCP is not automatic capture.

The shared [host contract v1](coding-contract.md) retains scoped IDs and legacy payload hashes.
Hooks inject bounded untrusted memory, including the actual working-memory string projection.
Missing/blank final assistant text discards an incomplete paired capture. Deliberate user-only
MCP writes remain valid. A final reply does not verify tests passed or code is correct.

The optional local memory page exposes profile/history/corrections/forgetting and passed bounded
real browser/writer/graph checks. The optional [remote server](coding-remote.md) uses direct TLS,
project OAuth audiences, one configured owner subject and explicit read/write scopes. A real local
Keycloak/PKCE/consent/HTTPS/MCP lab passed 41/41 checks and a separate lifecycle run passed 27/27.
Actual Claude **cloud** connector acceptance remains unverified. No service starts by default.

Baseline queued acknowledgements remain **non-durable**. The opt-in `writeJournal` host capability
is **BUILT / WIRED**: transactional receipts, scoped duplicate/conflict retention and recovery of
never-started work. Interrupted writer attempts become Unknown and are not replayed; a graph source
is not proof of completed extraction. A bounded real Qwen/Bitdeer + Neo4j/Ollama/OAuth control
passed 27/27 crash/recovery checks; two GLM writer runs exceeded their observation windows and
remain failed runs. This is infrastructure evidence, not a model-quality comparison. Scoped
recall diagnostics and preview/evidence expansion are not capabilities of this baseline.

**Actual extraction path — BUILT / WIRED, not benchmark-measured.** `ExtractionResult.Path`
reports writer, extractors, writer failure followed by extractors, pre-extracted input, skipped or
unknown. Coding HTTP/MCP job receipts preserve this independently of ingestion success. The host
permits extractor fallback only through `allowExtractorFallback`; it remains off by default.

**Storage judge selection — BUILT / WIRED, not newly benchmark-measured.** A configured endpoint can
be selected by exact name independently of retrieval blend order. The coding host requires
`closingJudgeName` for external closings; omission uses its host-model judge. No new threshold,
prompt, or model is promoted by this configuration change.

**Explicit ingestion intent — BUILT / WIRED, not benchmark-measured.** `ExtractionRequest.InputMode`
lets a caller require one conversation turn through an enabled writer, or import through configured
extractors. Omission preserves existing behavior; adapter defaults and presets remain unchanged. This controls
selection and validates request shape, not memory quality. See [the extraction guide](getting-started.md#42-extract-long-term-memory).

The existing MCP extraction tool now exposes this optional input mode. Core batch extraction also
validates all requests' scope/owner decisions before provider or persistence work, and reuses those
decisions on both batch and per-request paths. These guarantees are locally tested; they do not add
authentication, change ownership permissions, or make the whole batch one transaction.

**Pending-turn visibility — BUILT / WIRED, not benchmark-measured.** The Agent Framework adapter can
include outstanding same-store, same-owner, same-session user turns while its built-in queue extracts
long-term memory. `IncludePendingTurns` is off by default and uses history admission and deduplication.
Failed attempts return to ordinary persisted-history coverage; this is not durable retry or a guarantee
of successful extraction. See [the adapter guide](agent-framework.md#reading-a-turn-while-it-is-still-being-learned).

This is not a feature page. Several sections below describe things this library does not do, does
partially, or does in a way that has never been measured. That is the point: a memory map that only
lists strengths is a brochure, and you cannot plan against a brochure.

**If you arrived looking for "short-term, long-term and reasoning memory," start at
[§2](#2-two-vocabularies-three-memory-layers-six-memory-types).** This document uses two vocabularies
side by side: the three **layers** that name the public API, and six **types** that name capabilities.
§2 maps them onto each other, says where the mapping breaks, and corrects the claims about this
library that the code does not support.

---

## How to read the status labels

Three words are used throughout, and they mean three different things:

| Label | Means |
|---|---|
| **BUILT** | The type, query, or option exists in the codebase. |
| **WIRED** | It is reachable from configuration or from a first-party read/write path — not just present. |
| **MEASURED** | Its effect has been observed in an evaluation run, and the number is written down. |

Most published memory claims — in this project and elsewhere — answer the first question and are
presented as though they answered the third. Everything in [§6](#6-our-coverage-today) is labelled.

Every claim about *this* library cites a file. Where a number is given, its source is named. Where
something is unmeasured, it says so.

---

## 1. What an agent memory system is for

A **store** answers *"what did I write?"*

A **memory system** answers *"what should I know right now?"*

The gap between those two questions is not schema, scale, or embedding quality. It is that a memory
system makes decisions a store declines to make: what to keep, what to rank down, which of two
incompatible beliefs is current, whose it is, when it was true, and — the decision that subsumes all
the others — what fits in the few thousand tokens that actually reach the model.

| Decision | A store's answer | A memory system's answer |
|---|---|---|
| What to keep | everything | what earns its slot |
| Two incompatible beliefs | both | one, with the other superseded and dated |
| Whose it is | a column | a constraint enforced inside retrieval |
| When it was true | a timestamp | two clocks, both honoured on the live path |
| Why you believe it | a foreign key | a specific message and a named extractor |
| What reaches the model | everything matching | a budgeted, deduplicated, calibrated selection |

### The memory types

The six types below are not a storage taxonomy. They are a taxonomy of **questions an agent has to
answer about itself and its world**. Each one is a distinct type because no other type can answer its
question, not because it needs its own table.

| Type | The question it answers |
|---|---|
| **Semantic** | What is true about the entities I deal with, independent of when I learned it? |
| **Episodic** | What happened, in what order, and who said it? |
| **Procedural** | How do things get done here? |
| **Prospective** | What am I supposed to do later — and has "later" arrived? |
| **Meta-memory** | How much should I trust what I just recalled? |
| **Agent-episodic (reasoning traces)** | Have I attempted something like this before, and how did it go? |

These six are *not* the three memory layers this project ships and publishes. They overlap, they do not
line up one to one, and neither vocabulary subsumes the other —
[§2](#2-two-vocabularies-three-memory-layers-six-memory-types) maps them.

---

## 2. Two vocabularies: three memory layers, six memory types

This project publishes **two** vocabularies for one system, and until this section existed the document
used only one of them. A reader arriving from the README or a public write-up looks for *short-term /
long-term / reasoning* and finds none of those words below. That was a documentation defect, and this
section is the bridge.

- **Three memory layers** — *short-term*, *long-term*, *reasoning*. This is the **product vocabulary**.
  It is the public API surface (`ShortTermMemoryService`, `ILongTermMemoryService`,
  `IReasoningMemoryService`), the namespace layout (`Domain/ShortTerm`, `Domain/LongTerm`,
  `Domain/Reasoning`), and the framing used in [`README.md`](../README.md) and
  [`architecture.md`](architecture.md). It is also **upstream's** vocabulary — `neo4j-labs/agent-memory`
  groups its Python package into `short_term.py` / `long_term.py` / `reasoning.py` under a module
  docstring naming exactly those three, and its README presents them as three columns. Keeping it is an
  interop and TCK decision, not a stylistic one, and it is locked under SemVer at 1.3.0.
- **Six memory types** — semantic, episodic, procedural, prospective, meta-memory, agent-episodic
  ([§1](#1-what-an-agent-memory-system-is-for)). This is the **analysis vocabulary**, used everywhere
  else in this document. It appears nowhere in the code, deliberately: it exists so that *"this system
  has no procedural memory"* is a sentence that can be said at all.

The layers answer **where memory is kept**. The types answer **what memory can do**. Neither replaces
the other, and the rest of this document uses both.

[§2.6](#26-what-was-added-since-and-where-it-lands-on-this-map) places the eight capabilities added
since this section was written onto both vocabularies. None of them is a seventh type, all of them are
off by default, and six of them have never been measured.

### 2.1 The three layers, as the code defines them

| Layer | Public entry point | Node labels | Automatic producer | Status |
|---|---|---|---|---|
| **Short-term** | `ShortTermMemoryService` | `Conversation`, `Message` | yes — `Neo4jChatHistoryProvider` persists every turn | BUILT, WIRED, MEASURED |
| **Long-term** | `ILongTermMemoryService` | `Entity`, `Fact`, `Preference` (+ `Extractor`, `Schema`) | yes — the extraction pipeline | BUILT, WIRED, MEASURED |
| **Reasoning** | `IReasoningMemoryService` | `ReasoningTrace`, `ReasoningStep`, `ToolCall`, `Tool` | **no** | BUILT, WIRED, MEASURED **in part** (procedural harness) |

> Those are the labels of the **base** schema, present on every database. A schema extension can add
> more — the `working-memory` extension adopts upstream's `:User` for a per-owner profile block that
> belongs to no layer — but only on a database whose operator applied that extension's DDL, and only
> when the host named it in `Neo4jOptions.Extensions`. Default is the empty set.
> [§2.6](#26-what-was-added-since-and-where-it-lands-on-this-map) and
> [`docs/extensions/`](extensions/README.md).

**Short-term memory** is durable, session-scoped message storage.
`(:Conversation)-[:HAS_MESSAGE]->(:Message)`, written by
[`ShortTermMemoryService`](../src/AgentMemory.Core/Services/ShortTermMemoryService.cs) over
[`MessageQueries`](../src/AgentMemory.Neo4j/Queries/MessageQueries.cs) and
[`ConversationQueries`](../src/AgentMemory.Neo4j/Queries/ConversationQueries.cs). Two independent read
paths, each with its own budget: chronological (`GetRecentBySession`, ordered by `timestamp DESC`,
`MaxRecentMessages = 10`) and semantic (`SearchByVector` over `message_embedding_idx`,
`MaxRelevantMessages = 5`). A "session" here is a `session_id` **string** denormalised onto nodes —
there is no session node, no lifecycle, no open or close. Two ordering edges are written,
`FIRST_MESSAGE` and `NEXT_MESSAGE`, and the source says plainly that neither is ever read or traversed
(`MessageQueries.LinkNextMessage`, doc comment); order is always recovered from the `timestamp`
property. **Nothing in this layer expires** — see [§2.4](#24-claims-in-circulation-that-the-code-does-not-support).

**Long-term memory** is the knowledge graph: `Entity` / `Fact` / `Preference` — exactly the three
members of [`MemoryNodeKind`](../src/AgentMemory.Abstractions/Domain/MemoryNodeKind.cs), which is also
the boundary of every maintenance mechanism in the system. Decay, access tracking, `:MemoryReadAudit`,
lifecycle history and supersession all stop at that boundary; messages and traces receive none of them.
This is the only layer with an automatic producer — the extraction pipeline
([`PersistenceStage.cs`](../src/AgentMemory.Core/Extraction/PersistenceStage.cs)) fills it with no
application code at all.

**Reasoning memory** is a ReAct-trajectory graph:
`(:ReasoningTrace)-[:HAS_STEP {order}]->(:ReasoningStep)-[:USES_TOOL]->(:ToolCall)-[:INSTANCE_OF]->(:Tool)`
([`ReasoningQueries.cs`](../src/AgentMemory.Neo4j/Queries/ReasoningQueries.cs),
[`ToolCallQueries.cs`](../src/AgentMemory.Neo4j/Queries/ToolCallQueries.cs)). Recall is owner-scoped
task-text vector search over `task_embedding_idx`, budgeted at `MaxTraces = 3` and delivered as
`MemoryContext.SimilarTraces`. It is structurally the second-most developed part of the schema and the
least exercised part of the product: it has **no automatic producer**, and it is off by default in the
only agent-framework adapter. Full detail in [§6.6](#66-agent-episodic-reasoning-traces--built-wired-measured-in-part).

### 2.2 The mapping

Layers to types. Coverage words are the status labels from the top of this document.

| Layer | Cognitive type it implements | Coverage |
|---|---|---|
| **Short-term** | **Episodic** — the storage half only | PARTIAL. Turns are stored with `role` and `timestamp`, and nothing mines them. Order is stored and never *returned as order*: the recency leg gives an unordered top-10 by timestamp, the relevance leg an unordered top-5 by cosine, and the two ordering edges are never traversed. |
| **Long-term** | **Semantic** | FULL — BUILT, WIRED, MEASURED. [§6.1](#61-semantic-memory--built-wired-measured) |
| | **Episodic** — the assistant-originated half | BUILT, WIRED, **default off**, **MEASURED** (2026-08-10). `AssistantContentMode.Utterance` stores `assistant \| recommended \| X` as an ordinary `:Fact`. Capture +42% facts; retrieval **32.3% of the structured budget in 33/50 questions**; cost **+23.1% prompt tokens**; accuracy unmoved. [§6.2](#62-episodic-memory--built-wired-measured-default-off) |
| | **Meta-memory** — substrate only | Confidence, `MemoryTrustLevel`, `access_count`, `:MemoryReadAudit`, `IMemoryHistoryService` — all scoped to the three long-term kinds. [§6.5](#65-meta-memory--substrate-only) |
| | **Prospective** — writer, live gate *and* query-triggered firing, all **default off** | `valid_from` / `valid_until` exist on `Fact`; `TemporalValidityMode.Extract` (1.4.0) populates them, `RecallOptions.ValidTime = Current` honours them on both live fact paths, and `RecallOptions.ProspectiveFiring` volunteers newly-due and soon-expiring facts by time alone. Still nothing **wall-clock**-triggered: no timer, no scheduler. Oracle-validated on the time-grounded corpus; firing itself unmeasured. [§5.5](#55-temporal-validity), [§6.4](#64-prospective-memory--expression-gating-and-query-triggered-firing-all-opt-in) |
| **Reasoning** | **Agent-episodic** | BUILT, WIRED (task-similarity recall only), MEASURED **in part** — the procedural harness exercises recall end to end; the benchmark corpus still holds no traces. [§6.6](#66-agent-episodic-reasoning-traces--built-wired-measured-in-part) |
| | **Procedural** — promoted traces | BUILT, WIRED, MEASURED. `TraceKind.Procedure` promotes a trace to a reusable, prune-exempt procedure, retrieved through the opt-in `proceduresOnly` filter (default inactive). [§6.3](#63-procedural-memory--built-wired-measured-one-discriminating-task) |

And the reverse view, which is where it stops being tidy:

| Cognitive type | Product layer that owns it |
|---|---|
| Semantic | Long-term. The only clean one-to-one. |
| **Episodic** | **Split across short-term and long-term.** See [§2.3](#23-where-the-mapping-is-imperfect). |
| Procedural | Reasoning — as promoted traces (`TraceKind.Procedure`), not as a layer of its own |
| Prospective | *none* as a node kind — properties live on `Fact`. A **writer** exists (`TemporalValidityMode`, default off), the **read gate** is built (`RecallOptions.ValidTime`, default `Ignore`), and **query-triggered firing** now ships (`RecallOptions.ProspectiveFiring`, default off, additionally gated on `ValidTime == Current`). Only the wall-clock scheduler is absent, deliberately. |
| Meta-memory | *none named* (substrate lives in long-term; the README files it under "Memory Governance") |
| Agent-episodic | Reasoning. One-to-one in name. |

### 2.3 Where the mapping is imperfect

Four places, stated plainly.

**1. Episodic memory is split across two layers, and the layer name sends you to the wrong one.**
Ask an agent *"what did you recommend last time?"*. The product vocabulary points at **short-term
memory** — it is conversational, recent, session-scoped, everything the name suggests. The verbatim
turns are indeed there, and nothing mines them. The mechanism that can actually answer lives in
**long-term memory**: `AssistantContentMode.Utterance` emits a `:Fact` triple with `assistant` as the
subject, retrieved through the *semantic* vector index, against the *semantic* budget
(`MaxFacts = 10`) — and its default is `Ignore`, so out of the box the answer is in neither layer.
Measured on 2026-08-10 and recorded in
[`AssistantContentMode.cs`](../src/AgentMemory.Abstractions/Options/AssistantContentMode.cs) lines
6-17: given a turn where the assistant recommended a specific film, the stored memory was
`User asked about …` / `User is interested in …` and the recommendation existed nowhere in the graph.

**2. Two of the six types still have no layer at all.** Prospective and meta-memory are not absent
because they were assigned somewhere unhelpful — there is no product word for them. Procedural left
this list in the [Unreleased] work: it now lives inside the reasoning layer as a **promoted trace**
(`TraceKind.Procedure`, [§6.3](#63-procedural-memory--built-wired-measured-one-discriminating-task)),
which is a product word, if a borrowed one. A reader given only "three memory layers, not one" still
has no vocabulary in which to notice the remaining absences. That is the difference between a
taxonomy with gaps and a taxonomy that hides them, and it is the reason this document keeps the
six-type vocabulary.

**3. GraphRAG is classified by neither taxonomy.** It has its own budget (`MaxGraphRagItems = 5`), its
own context section (`MemoryContext.GraphRagContext` / `GraphRagItems`) and its own retrievers
(`HybridRetriever` with RRF, `FulltextRetriever`). It is not one of the three layers and it is not one
of the six types. A retrieval channel with an index, a budget and a context section that no vocabulary
owns is a channel whose quality nobody owns.

**4. The three layers are not peers, and "layers" implies they are.** Long-term has an automatic
producer, decay, access tracking, a read audit, trust levels, lifecycle history, supersession,
bitemporal recall and measured evaluation. Short-term has a write path and two read queries. Reasoning
has the richest schema of the three and no producer at all. Presenting them as three equal layers is
the mechanism by which "reasoning memory" reads as a shipped capability when what shipped is a schema.

### 2.4 Claims in circulation that the code does not support

Each item below is a phrase that appears in this project's own published material or follows directly
from it. Each is corrected against the code. Where a claim is *partly* true, the true part is kept.

**"Short-term memory."** The adjective is a storage-tier claim, and the tier does not exist. There is
no TTL, no eviction, no retention window, no size cap, and no participation in decay — `Message` and
`Conversation` carry none of `confidence`, `access_count`, `last_accessed_at` or `invalidated_at`, and
`DecayQueries.BuildPrune` is called only for entities, facts and preferences. Nothing summarises or
compresses messages. `ShortTermMemoryOptions` has exactly two numeric knobs
(`DefaultRecentMessageLimit = 10`, `MaxMessagesPerQuery = 100`) and both are **read-time only**.
Messages are retained permanently until an application calls `ClearSessionAsync`, which is a hard
`DETACH DELETE` of the whole session. The only bound that functions is a 10-item read window over an
unbounded log. **Accurate phrasing: "conversation memory — durable, session-scoped message storage
with a configurable recall window."**

**"Sessions," as a lifecycle.** A session is a string. `SessionInfo`
(`Domain/ShortTerm/SessionInfo.cs`) is the only type modelling session close, via `EndedAtUtc`, and a
repo-wide search finds no producer and no consumer for it anywhere in `src/` — it is a dead type.
`ISessionIdGenerator` is registered in DI, and its `GenerateSessionId` has **zero production callers** —
only the interface declaration, the implementation and a unit test — so the `PerDay` and
`PersistentPerUser` values of `SessionStrategy` are BUILT and unreachable.

**Conversation archival, as a working hygiene pass.** `ConsolidationQueries.ArchiveExpiredConversations`
sets `c.archived = true`, and no recall query filters on it: `GetRecentBySession`, `GetAllBySession`,
`GetByConversation`, `SearchByVector`, `ConversationQueries.GetBySession` and `ListSessions` contain no
`archived` predicate. An archived conversation stays fully recallable; the flag is read back only by
the record mapper (`Neo4jConversationRepository`) and by the archival query's own
already-archived guard. `SchemaQueries.ConversationArchivedIndex` creates `conversation_archived_idx`,
which backs zero queries. The pass also has no hosted service and no timer — the only production
caller of `ConsolidateAsync` in the repository is the CLI `memory consolidate` verb, and
`ConsolidationOptions.DryRun` defaults to `true`, so nothing mutates without `--apply`. And its cutoff predicate is
`c.updated_at < datetime($cutoff)`, while `updated_at` is bumped only by `ConversationQueries.Upsert`;
all three message-write paths MERGE the conversation with `ON CREATE SET` only, so writing a message
never touches it. The predicate therefore measures conversation *age*, not inactivity. BUILT; not
WIRED to any automatic path; UNMEASURED — the consolidation tests assert returned counts, never that
archiving changes what recall returns.

**Dreaming, as two consolidation operations (experimental, `AMDREAM001`, off).** `ConsolidationOptions.CloseGenericEntities`
reads the live entities and every live fact's and preference's text (`ConsolidationQueries.LiveEntities`,
`LiveStatementTexts`), decides in code (`GenericEntityRule`: a typed name of at most four words that is an `OBJECT`, or
lower-case and not a `PERSON`; closed when its owner's facts or preferences name it as whole words, spared when nothing
does), and closes the entities and their `RELATED_TO` connections by id. `CloseUnsaidPreferences` reads each live
preference with the first message it was `EXTRACTED_FROM` and up to two earlier messages of the same role in that
conversation (`LivePreferenceSources`), and asks an `IPreferenceSourceCheck` (the LLM package's asks the host's chat
model) per source message; only a "guess" is closed, and a failed or unreadable answer closes nothing. Both are dry runs
unless asked, list every proposal (`ConsolidationReport.Proposals`), and close only approved proposals when
`ApprovedProposals` is given. BUILT; WIRED only to the CLI verb and to a host that calls `ConsolidateAsync`; MEASURED in
the router arena as the passes P4s and P3q (internal experiment records 7 and 10), not yet through this
code on a stored world.

**"A POLE+O model."** POLE+O is real as a *default prompt vocabulary* and as the shape of the
persisted `:Schema` document. It is not a model in the sense of a constraint. **Nothing validates an
entity's type.** `Entity.Type` is a `required string` that reaches Neo4j as free text.
[`EntityType`](../src/AgentMemory.Abstractions/Domain/LongTerm/EntityType.cs) — the canonical POLE+O
constant list, with `IsKnownType` and `Normalize` — has **zero callers in `src/` and `tools/`**.
`DefaultSchemas.GetPoleoEntityTypes()` is a faithful port of the upstream catalogue but is only
serialised into `:Schema` nodes; no write path reads it back to check anything.
`LlmExtractionOptions.EntityTypes` defaults to the five POLE+O names and is a user-replaceable
`IReadOnlyList<string>` that goes straight into a prompt; the only post-processing is a four-entry
synonym map, and an off-model type is never rejected. A fourth list,
`Neo4jEntityRepository.ValidEntityLabels`, decides which types and subtypes become Neo4j labels — 21
flat names that disagree with `DefaultSchemas` in both directions: of PERSON's six declared subtypes
only `INDIVIDUAL` survives, and `ANIMAL`, `BUILDING`, `CONFERENCE` and `GROUP` appear in no schema.
The parity verifier does not cover this: it gates labels, relationship types and property *names*, not
dynamic entity labels or type/subtype validity.

**"Facts with provenance," read as per-statement attribution.** `EXTRACTED_FROM` is written for facts,
entities and preferences, at **batch** resolution — the full mechanism and its measured mean-12
fan-out are in [§5.1](#51-provenance). Two further limits belong here: `EXTRACTED_BY`, the edge naming
which extractor produced an item, is implemented
(`IExtractorRepository.CreateExtractedByRelationshipAsync`) and has **zero production callers**, so
`EntityProvenance.Extractors` is structurally always empty; and the confidence, character-offset and
context arguments that `IEntityRepository`'s provenance overload accepts are never supplied by
`PersistenceStage`, so span-level provenance is BUILT end-to-end and never populated. The fact and
preference provenance methods do not have those parameters at all.

**"Temporal validity," read as a default behaviour.** The *transaction* clock is real and enforced
everywhere. The *valid-time* clock is no longer inert — but everything about it is opt-in:
`TemporalValidityMode.Extract` (1.4.0) is the writer, `RecallOptions.ValidTime = Current` applies the
valid-window clauses on both live fact paths, and supersession stamps `valid_until` as it closes a
fact. Both switches default off. Full treatment in [§5.5](#55-temporal-validity). **Accurate
phrasing: "valid-time capture and live gating both exist, both opt-in and off by default."**

**"Decay," unqualified.** Both forms ship **off**. Decay-based *ranking* requires a profile above the
`MemoryProfile.Parity` default, which sets recency weight 0 and structural γ 1.0. Decay-based
*forgetting* runs only when explicitly invoked; `MemoryDecayOptions` states it in the source. What *is*
on by default is the ACT-R **input** maintenance — `last_accessed_at` and `access_count` are updated on
every recall and consumed by nothing unless you opt in. The honest word is **"(opt-in)"**.

**"Optional geo enrichment."** This is the clearest mismatch found. Geo *storage* is real: `Entity`
carries `Latitude`/`Longitude`, they are written as a Neo4j `point({latitude, longitude})`, read back
WGS-84-correct, and `entity_location_idx` is a genuine point index created at bootstrap. Geo
*enrichment* does not exist. `IGeocodingService.GeocodeAsync` has **zero callers in `src/`, `tools/`
and `samples/`** — the only invocations in the repository are its own unit tests. `WithEnrichment(...)`
registers the Cache → RateLimit → Nominatim chain into DI where nothing resolves it. The one component
that could have connected them,
[`BackgroundEnrichmentQueue`](../src/AgentMemory.Core/Enrichment/BackgroundEnrichmentQueue.cs), takes
`IEnumerable<IEnrichmentService>` rather than `IGeocodingService`, writes only `Description`, is
`internal sealed`, and is **never registered in DI anywhere in the repository**. The geo *query*
surface is orphaned too: `SearchByLocationAsync` and `SearchInBoundingBoxAsync` exist on
`IEntityRepository` and in Cypher, are not exposed on `ILongTermMemoryService`, are not exposed by any
MCP tool, and have no caller outside unit tests. **Accurate phrasing: "geospatial storage and
radius/bounding-box queries on entities, populated by the caller."** The word *enrichment* implies
automatic population, and there is none.

**"Reasoning traces are first-class citizens," read as default behaviour.** The schema is first-class;
the behaviour is opt-in and, from a host, one-directional. There is no interceptor, middleware or
pipeline hook that starts a trace — the only production callers of `StartTraceAsync` are the MAF
recorder and the MCP tool, both of which an application author must call explicitly.
`AgentFrameworkOptions.PersistReasoningTraces` defaults to `false`, and with it off `AgentTraceRecorder`
returns synthetic in-memory objects and never contacts Neo4j; `ContextFormatOptions.IncludeReasoningTraces`
defaults to `false`, so a persisted trace is discarded before it reaches the model anyway. The MCP
server's reasoning surface is **write-only** — `memory_start_trace`, `memory_record_step`,
`memory_record_tool_call`, `memory_complete_trace`, and no read tool for traces, steps or tool calls;
the only read is the `similarTraces` array inside `memory_search` / `memory_get_context`, which returns
traces without their steps. `GetTraceWithStepsAsync` has no caller in `src/` at all. The trace-to-conversation
edges that would make a trajectory traversable (`INITIATED_BY`, `HAS_TRACE`/`IN_SESSION`,
`TRIGGERED_BY`), together with the `:TOUCHED` edge to the knowledge graph, are all implemented and
called by nothing outside the CLI evaluator and tests. **"How the agent got there" is representable in this
schema and is not, today, queryable through any shipped host surface.** The one claim that survives
intact is *similar-task retrieval* — and what it renders is now configurable:
`ContextFormatOptions.IncludeTraceOutcomes` (default `false`) upgrades the MAF rendering from a bare
task title to `task: outcome`, with `ProcedureTrustClause` appended so the untrusted-content framing
from issue #92 no longer instructs the model to ignore the feature. With the flag off, the renderer
still emits `t.Task` and nothing else, dropping outcome and success.

**Two shipped samples report a persistence that does not happen.**
`samples/AgentMemory.Sample.MinimalAgent/Program.cs` and
`samples/AgentMemory.Sample.BlendedAgent/Program.cs` both record a trace and log
`"Trace recorded successfully."`, and neither sets `PersistReasoningTraces`, so nothing is written to
Neo4j. Their `catch` blocks, commented as "expected when no live Neo4j instance is available", are
unreachable on that path because the disabled path never contacts Neo4j. This is a defect in shipped
teaching material, not a documentation nuance.

**Measured status of this section.** The message store is measured incidentally: the corpus probe
[`k6-trace-probe.json`](../artifacts/evaluation/k6-trace-probe.json) (2026-08-09) counts 14,621
messages and 10,382 entities in the evaluation graph. In the same probe, **traces: 0, steps: 0**, with
`task_embedding_idx` and `reasoning_step_embedding_idx` both ONLINE — so the zero is real emptiness,
not index failure. Archival read-back, the unindexed-scan cost in [§2.5](#25-two-defects-this-mapping-surfaced),
the geo surface and the step/tool-call surfaces are **UNMEASURED**; only live-Neo4j integration tests
touch the last of these.

### 2.5 Two defects this mapping surfaced

Neither had been recorded anywhere before this section was written. One is in the short-term layer,
one in the reasoning layer.

**`Message.session_id` was the primary recall predicate and had no index. FIXED.**
`GetRecentBySession`, `GetAllBySession` and `DeleteBySession` all match
`(m:Message {session_id: $sessionId})`, and `SchemaQueries.PropertyIndexes` contained
`conversation_session_idx`, `message_timestamp_idx` and `message_role_idx` — and no index on
`Message.session_id`. The planner had no seek for that predicate, so the plan was proportional to the
**total number of messages in the store**, not to the session. This was a port-introduced regression:
upstream's `Message` has no `session_id` property at all and reaches messages by traversing the indexed
`Conversation.session_id`. We denormalised the property and did not index it. Combined with the absence
of any expiry mechanism, the scanned set grew without bound for the life of a deployment.

Closed by `message_session_timestamp_idx` (`SchemaQueries.MessageSessionTimestampIndex`, migration
`0007_message_session_timestamp.cypher`), a **composite** on `(session_id, timestamp)`: `session_id`
leads so its prefix serves all three queries above, and the trailing column is pushed into the index
for `TemporalQueries.GetRecentMessagesAsOf`, which adds a `timestamp <= $asOf` range to the same
equality. Note the failure mode this had, because it generalises: the fallback plan was not always a
full label scan — the planner could also walk `message_timestamp_idx` backwards until `$limit` matches
accumulated, which is **fast for the session just written to and unboundedly slow for an idle session
in a busy store**. A defect that is bimodal on data distribution rather than uniformly slow is one that
benchmarks on a fresh store will not reproduce.

**`:ToolCall` nodes are orphaned by every deletion path, and `:Tool` counters drift upward
permanently.** `ReasoningQueries.DeleteBySession` and `PruneSessionTraces` both `DETACH DELETE` the
trace and its `ReasoningStep` children, and neither touches the `ToolCall` nodes hanging off those
steps — no query in the repository `DETACH DELETE`s a `ToolCall`. After `ClearSessionAsync` or any
retention prune, those nodes survive, invisible to `ToolCallQueries.GetStats` (which traverses from the
trace) yet still counted in the `:Tool` aggregate, whose `total_calls` / `successful_calls` /
`failed_calls` counters are only ever incremented. Any future tool-reliability prior built on `:Tool`
inherits a monotonically drifting denominator.

### 2.6 What was added since, and where it lands on this map

Eight capabilities are collected below — seven that shipped after the mapping above was written, plus
procedural promotion, which §2.2 already places but which belongs here as the fourth shipped schema
extension. **Not one of them is a seventh memory type**, and saying so is the useful part of this
section: three are new *kinds* or *tiers* inside existing types, one is a new *read mode*, one is a
rendering layer, one is plumbing. **Each ships off unless its row says otherwise** — the flag is named in each row, and
the full posture table lives in
[`architecture.md` §3.6](architecture.md#36-this-cycles-capabilities-ship-dark-unless-stated-otherwise).

| Addition | What it actually is | Type it serves | Own channel + budget? | Status |
|---|---|---|---|---|
| **Recall fan-out** (`MemoryOptions.FanOut`) | Per-memory-type sub-queries retrieved separately and merged into the monolithic sections by id, keeping the higher score | All five — each leg carries a `MemoryTypeAffinity` | **No** — merged sections are re-capped at the existing `MaxX`, so budgets are never multiplied | BUILT, WIRED, **UNMEASURED**, off by default (`MemoryOptions.FanOut.Enabled`) |
| **Working memory** (`working-memory` ext) | A compiled per-owner profile block on an adopted upstream `:User`, fetched by **point-read** rather than vector search | Semantic, mostly — stable facts, active preferences, top entities | **Yes** — its own read path and its own `MaxTokens = 300` budget | BUILT, WIRED, **UNMEASURED** (`MemoryOptions.WorkingMemory.Enabled`) |
| **Derived / arithmetic** (`arithmetic` ext) | A `fact_kind` **within** semantic memory: `fact_kind='derived'` on an ordinary `:Fact`, with `DERIVED_FROM` edges | Semantic — [§4.1a](#41a-derived-knowledge--a-capability-of-semantic-memory-not-a-seventh-type) argues the case for and against a seventh type and settles it | **No, deliberately** — it shares `:Fact`'s index and `MaxFacts` | BUILT, WIRED, **UNMEASURED** (`MemoryOptions.Extraction.DerivedMemory.Enabled`) |
| **Prospective firing** | The third of [§4.4](#44-prospective-memory)'s three mechanisms, in its query-triggered form | Prospective | **Yes** — `MaxDueItems = 5`, never competing with `MaxFacts` | BUILT, WIRED, **UNMEASURED** (`RecallOptions.ProspectiveFiring`, **plus** `ValidTime = Current`) |
| **Historical fact recall** (`MemoryOptions.ResolveHistoricalPeriods`) | A year or month can contain more than one valid job. A fact learned later can explain an earlier event. Use explicit as-of recall for beliefs held at a past instant. | BUILT and WIRED, opt-in | Neo4j integration tests cover state overlap, event precision, competing role holders, pending identities, incomplete relationship pages, owner scope and scored retrieval. Retrieval is bounded. Answer quality remains unmeasured. [Limits](getting-started.md#historical-fact-recall) |
| **Look-ahead recall** (`RecallOptions.Upcoming`, `TimeWindows`, `OverlapExpansion`) | Three **time-predicate** reads after the scored sections: what starts in the next two weeks for a question that looks ahead; the facts dated inside a period the question names or anchors on an event ("go-live week"); the facts that overlap the dated facts recalled. Needs dated facts: with the store-aware writer, `LlmExtractionOptions.DatesFromText` reads the dates its words state into date fields | Prospective and semantic | **Yes** — `MaxUpcomingItems = 5`, `MaxWindowItems = 10`, `MaxOverlapItems = 5`; the gate does not judge them | BUILT, WIRED, **MEASURED on one scenario** (on in Recommended). Bruna's go-live (`tools/AgentMemory.Scenarios`), 130 statements, 119 live facts, GLM-5.3-Flash and JEV, one run: with look-ahead the clash question reached the prompt with both facts; without it the trip was not among the judge's 50 candidates. One scenario and one run each: not a benchmark |
| **Legible forgetting** | A **summary of absence**: on a fact section that came back empty from a search that ran, one probe reports what decay let go — topic, count, dates, never content | **Meta-memory.** This is the first thing in the system that reports negative evidence, the gap [§4.5](#45-meta-memory) names as usually unrecorded | No — one extra probe on an existing index, at most one summary | BUILT, WIRED, **UNMEASURED** (`RecallOptions.LegibleForgetting`) |
| **Delta recall** (`delta-recall` ext) | A **read mode**, not a store: eight buckets over clocks that were already being written, asking "what changed since I last looked?" | Cuts across semantic and episodic; holds nothing of its own | No — a separate call (`RecallChangedSinceAsync`), not a section of assembled context | BUILT, WIRED, **UNMEASURED** (`AgentFrameworkOptions.InjectDeltaOnSessionResume`) |
| **Procedural promotion** (`procedural` ext) | `TraceKind.Procedure` on a reasoning trace, plus the prune exemption that makes it survive | Procedural | Shares the trace channel; `proceduresOnly` is a filter, not a budget | BUILT, WIRED, **MEASURED** on one discriminating task ([§6.3](#63-procedural-memory--built-wired-measured-one-discriminating-task)). Nothing promotes automatically — a host calls the promotion service; the `proceduresOnly` filter is `null` (inactive) by default, and rendering an outcome needs `ContextFormatOptions.IncludeTraceOutcomes` |
| **Projection layer** | Where a rendering decision is made once instead of three times. Holds no memory | None — it renders what the others retrieved | n/a | BUILT, WIRED, **UNMEASURED** (six `MemoryProjectionOptions` flags) |
| **Access-tracking queue** | Moves decay's input writes off the caller's thread onto a root-owned queue | Meta-memory *substrate* — the same `access_count` / `last_accessed_at` inputs [§6.5](#65-meta-memory--substrate-only) already describes | n/a | BUILT, WIRED, **UNMEASURED** (`MemoryOptions.UseAccessTrackingQueue`) |

**The one row that changes a status word in this document is legible forgetting.** Meta-memory has
been "SUBSTRATE ONLY" throughout, on the grounds that every input needed for calibration is computed
and thrown away, and that misses go unrecorded. Legible forgetting does not lift that verdict — it
still changes no behaviour at a threshold, which is [§4.5](#45-meta-memory)'s admission criterion — but
it is the first mechanism here whose entire output is a statement about what the system **does not**
know. That is a different thing from a confidence score nobody acts on.

**Two of the eight also test §3 position 2** — *every memory type is a claimant on a shared, finite
channel* — and they answer it in opposite directions, on purpose. Working memory takes the position's
advice: its own read path, its own budget, no competition with `MaxFacts`. Derived memory deliberately
refuses it, sharing `:Fact`'s index and budget, and pays for that with a stated risk (derived facts
claim `MaxFacts` slots alongside the very inputs they summarise). Which of the two was right is a
measurement neither has had.

**What still has no measurement at all.** Six of the eight rows above say UNMEASURED, and that word is
load-bearing here rather than modest: these are capabilities whose *code paths* are proven by tests and
whose *effect on answers* is unknown. A reader planning against this document should treat the
right-hand column as the claim and the flag as the cost of finding out.

**Added later still: what the agent sees, and whether it is still true.** Four more changes land
inside existing types rather than beside them, and each was found and checked in simulated
conversations, not on the benchmark: dates reach the prompt at the precision they were stated, and an
event carries the day it happened ([§5.5](#55-temporal-validity)); a change of mind closes the value
it replaces ([§5.3](#53-contradiction-handling)); shared knowledge gets its own recall budget and label
([§5.6](#56-retrieval-budget)); and relationships between recalled people and things reach the prompt
([§6.1](#61-semantic-memory--built-wired-measured)). Unlike the rows above, one of them is **on by
default** (`IncludeDates`, `MemoryOptions.SharedRecallBudget = 3`); the rest are opt-in. The switches
and their defaults are in [`configuration/memory-options.md`](configuration/memory-options.md).

---

## 3. What makes a memory system great

**Compound-question judging: BUILT, WIRED, DEVELOPMENT-TESTED, default off.**
`MemoryGateOptions.CompoundQuestions` can judge up to three parts of a question over the existing
candidate pool, preserving the complete question, its baseline admissions, scope and clock. It adds
no searches and makes no memory-type routing decision. A System One detector and the host's chat
model plan the parts. Each approval uses its own threshold. A later refusal cannot undo an earlier
approval. A final live check can still remove unsupported evidence. The fixed-pool evaluator applies
the same thresholds to both arms. Combined scores are uncalibrated. A bounded fixed-pool development pilot did not qualify promotion:
no coverage gain, extra clutter and optional timeouts. Baseline coverage was already at ceiling, so
harder-world benefit remains unknown. No claim of improved recall, answers or cost is established.
See [the architecture contract](architecture.md#36-this-cycles-capabilities-ship-dark-unless-stated-otherwise).

Six positions, stated as claims so they can be argued with.

**1. The retrieval budget *is* the memory system.** Everything upstream of it is bookkeeping in
service of a few thousand tokens. A system holding a million excellent memories that assembles the
wrong 2,000 tokens is worse than one holding a thousand that assembles the right ones.

**2. Every memory type is a claimant on a shared, finite channel.** Adding a type without giving it a
dedicated budget — and preferably its own index — makes every existing type worse. This is the
strongest architectural argument for building new types on their own retrieval channel rather than
pouring everything into one embedding space.

**3. Candidate generation beats ranking.** A reranker reorders survivors. If candidate generation is
starved, a reranker reorders the wrong seven items and reports an improvement. Fix the recall ceiling
before tuning precision. Getting this order backwards produces measurable-looking gains on a broken
foundation — see [§5.4](#54-isolation) for the measured case in this library.

**4. Forgetting is about attention, not storage.** Storage is cheap. Attention is not. You are not
deciding what to delete, you are deciding what to **rank down** — which implies decay should be
non-destructive by default. The cost of a wrong deletion is unbounded; the cost of a wrong down-rank
is one mediocre retrieval.

**5. Reconcile on the write path, not the read path.** Read-time reconciliation pays on every query,
is nondeterministic, and leaves no record. Write-time resolution pays once and leaves an
artifact — a supersession edge is auditable; a read-time tiebreak is not.

**6. A metric that cannot fail is not a measurement.** If a provenance edge links a fact to the
*batch* it was extracted from, then "was this attributed correctly?" is satisfied by construction.
This library has exactly that defect today; it is documented in [§5.1](#51-provenance) rather than
quietly left in place.

---

## 4. The memory types in detail

### 4.1 Semantic memory

**Answers:** *What is true about the entities I deal with, independent of when I learned it?*

**Fails without it.** A travel agent. In March the user mentions in passing that they are vegetarian
and will not fly overnight. In August they say "book me to Lisbon for the conference." Without
semantic memory the agent asks again — or worse, doesn't, and books a red-eye with a chicken meal.

Note what that example actually demands: the fact must survive the session it was uttered in, **and**
be retrievable by a query sharing no vocabulary with the original utterance. "Book me a flight" has
to reach "dietary preference: vegetarian." A keyword index over a transcript will not do it. That
lexical gap is why semantic memory is a distinct type rather than a search feature.

**When it is the wrong tool.** Semantic memory is the most expensive kind of memory to be wrong
about, because it is the kind the agent stops questioning.

- *Flattening time-indexed statements into timeless ones.* "User works at Acme" becomes permanently
  true; a statement that was true when uttered outlives the world it described.
- *Promoting transient states to beliefs.* "User is frustrated" is an episode, not a fact. Stored as
  semantic memory it becomes a permanent character trait.
- *Budget consumption.* Every promoted fact is a permanent claimant on the retrieval budget. Semantic
  memory that grows linearly with conversation length is not consolidating, it is accumulating.

**How you would know it works.** Measure the fraction of correct answers whose supporting fact was
written in a **different session** from the query *and* has low lexical overlap with it. That slice
is the only one that isolates semantic memory from transcript search. Secondary signal: fact count
per entity should plateau. A curve that keeps rising means you are storing restatements.

#### 4.1a Derived knowledge — a capability of semantic memory, not a seventh type

*What follows from what I know?* The store holds `800` and `50`; the answer is `750`, and nothing ever
wrote it down. Roughly one in six benchmark questions is like this — a count, a difference, a
latest-of-chain, a list — and the answer is a property of a **set** while retrieval returns a sample of
it. No amount of better retrieval closes that gap.

The session accountant (30.6, `arithmetic` extension) materialises those aggregates as ordinary facts
carrying `fact_kind='derived'`, with `DERIVED_FROM` edges to their inputs and the arithmetic rendered
inline so it can be checked rather than trusted. **BUILT, WIRED, off by default**
(`MemoryOptions.Extraction.DerivedMemory.Enabled`); UNMEASURED end to end — the operator-correctness
check below is the gate it has to pass and has not been run against a scored benchmark.

**Why this is documented here and not as a seventh memory type.** The case *for* one is real: it
answers a question no other type can, which is this taxonomy's own admission criterion, and its trust
story genuinely differs — derived, not observed. The case against is what decides it. It answers *what
is true*, which is semantic memory's question, by other means; it shares semantic memory's substrate,
index, budget and failure modes; and §3 position 2 says a type earns the name when it earns its **own
retrieval channel and budget**, which this deliberately does not build. It is a `kind` within semantic
memory in exactly the way a promoted procedure is a `trace_kind` within reasoning memory.

It graduates to a seventh type if and when it gets a dedicated channel.

**When it is the wrong tool.** A derived fact is the most dangerous thing this system stores, because
it arrives wearing provenance that makes it look verified. Two mitigations are load-bearing rather than
nice: the arithmetic is deterministic (no model in the loop, so the only failure mode is a parsing bug),
and the staleness cascade runs *in the same statement* that retracts an input. An aggregate over a
superseded fact is a manufactured confident-wrong answer, and it is worse than having no aggregate.

**How you would know it works.** Recompute every materialised aggregate out-of-band from its
`DERIVED_FROM` inputs and compare exactly: the bar is **100%**, and a single wrong value rejects the
feature outright. Secondary signal: the answer-presence gate's checkable-count on numeric-answer
questions, which was structurally 0 before this existed.

### 4.2 Episodic memory

**Answers:** *What happened, in what order, and who said it?*

**Fails without it.** A support agent hears: "do the thing we agreed on last Tuesday." Semantic
memory knows the account ID and the communication preference. It does not know that on Tuesday **the
agent itself** proposed a partial refund and the user accepted it conditionally.

This is not hypothetical here. Measured on 2026-08-10 against this library's own extraction:
extraction mined the user's turns for facts *about the user*, and given a turn where the assistant
recommended a specific film, the stored memory was `User asked about …` / `User is interested in …`
— the recommendation itself existed nowhere in the graph. The rationale is recorded in
[`AssistantContentMode.cs`](../src/AgentMemory.Abstractions/Options/AssistantContentMode.cs) lines
6-17. The agent's own proposals were structurally unrepresentable.

Order is the other irreducible property. "The user changed their mind" is only expressible as a
sequence. No set of timeless facts encodes a reversal.

**When it is the wrong tool.**

- *As a primary retrieval surface*, raw episodes are high-volume and low-density. The same fact
  restated twenty times crowds out twenty distinct facts, because similarity search has no notion of
  redundancy.
- *Assistant content admitted as fact-shaped truth converts model speculation into recorded
  knowledge.* If you extract from assistant turns, the provenance must be marked model-generated —
  and many systems structurally cannot, because trust is stamped once per extraction request rather
  than per message. This library is currently one of them; see [§6.5](#65-meta-memory--substrate-only). If you cannot
  label it, do not promote it.

**How you would know it works.** Build a probe set whose answers depend on **sequence** or on
**assistant-originated content**: "what did you recommend?", "what did I change my mind about?",
"what did we decide before I mentioned the budget?" Score that slice separately from fact recall.
Second signal, and it is a trap-detector: check the fan-out of your provenance edges
([§5.1](#51-provenance)).

### 4.3 Procedural memory

**Answers:** *How do things get done here?*

**Fails without it.** A coding agent in a repository where the tests run under one specific command
with one specific environment variable, where a release requires the version bump *before* the tag
push, and where a particular build failure means a stale process is holding a file lock and must be
killed first. None of that is inferable from the source. Without procedural memory the agent
re-derives it every session, gets the ordering wrong a third of the time, and a human re-teaches it.

Note precisely what semantic memory cannot do here. It can hold "the test command is X" as a fact.
It cannot hold an **ordered, conditional trajectory with failure branches** — and the ordering and
the conditions are where the value is. Flatten a procedure into facts and you keep the vocabulary and
lose the method.

**When it is the wrong tool.** Procedural memory is a bet that the environment is stable, and a
confidently-retrieved stale procedure is *worse than no procedure*. The failure mode is specific: an
agent with no procedural memory investigates; an agent with a wrong one executes.

Generalisation is the second hazard. Promoting one successful trajectory to "the way we do this"
overfits to one episode's concrete arguments, and similarity search is exactly the mechanism most
likely to retrieve it for a superficially similar but materially different task.

An honest note that should temper any roadmap: the most effective procedural memory in wide use
today is a hand-written, version-controlled instructions file checked in beside the code. It has no
retrieval step, therefore no retrieval failure; it is always complete; and staleness is caught
socially, by a human reviewing the same diff that invalidated it. A learned procedural tier has to
beat "always right and always loaded."

**How you would know it works.** **Same-task second-attempt cost.** Take a task class; measure steps,
tool calls, and tokens on first encounter and on the *n*th. A flat curve means the procedural memory
is decorative. Then run the falsification test: change the environment so the stored procedure is now
wrong, and check whether the agent detects and updates, or loops. A procedural memory that cannot be
invalidated is not memory — it is a trap with a retrieval index.

### 4.4 Prospective memory

**Answers:** *What am I supposed to do later — and has "later" arrived?*

**Fails without it.** "Remind me to chase the vendor if they haven't replied by Friday." A
query-triggered memory system stores this flawlessly and never surfaces it, because on Friday nobody
asks. The subtler variant is worse: "once the migration ships, switch the default to X" is stored as
an ordinary fact, returned as noise against unrelated queries for weeks, and then indistinguishable
from noise on the day it matters.

**The distinction that clarifies the whole area.** Prospective memory is three separable mechanisms,
routinely conflated:

1. **Expression** — a schema that can represent "this holds from T." A validity window.
2. **Gating** — a read path that honours it: not surfaced before T, surfaced after.
3. **Firing** — acting at T with no query at all. A scheduler.

Most systems that claim prospective memory have (1) only. (1)+(2) gives **due-on-next-interaction**
semantics, which captures most of the value for a conversational agent at essentially zero
infrastructural cost — it is a predicate in a `WHERE` clause. (3) is a different risk class: it makes
the memory layer an *actor*, and actors need delivery guarantees, idempotency, retries, and defined
behaviour when they are wrong at 3 a.m.

**When it is the wrong tool.** When the trigger is the orchestrator's job. If the product already has
durable timers, a workflow engine, or a job queue, putting wall-clock firing in the memory layer
means implementing a scheduler badly, in a component whose failure mode is now "sends things."
Memory's defensible role is to be the **record** of the intention and the **gate** on its visibility.

**How you would know it works.** Two cheap counters:

- **Premature surfacing rate** — how often a not-yet-due item appears in assembled context. Target
  zero. Non-zero means expression without gating.
- **Due-item latency** — elapsed time between an item becoming due and the first assembled context
  containing it. Under purely query-triggered recall this is bounded below by the user's next visit,
  and that number is the product's honest promise.

**What is built here (30.7): expression, gating, and a *query-triggered* form of firing.**
`RecallOptions.ProspectiveFiring` volunteers newly-due and soon-expiring facts on the next recall,
selected by **time alone** — no embedding, no similarity floor. That is what makes it firing rather
than gating: the item surfaces because its moment arrived, not because the query happened to resemble
it, which is the distinction that matters since a reminder is off-topic by definition.

It is deliberately **not** mechanism (3) in the full sense. There is no timer, no wall-clock trigger,
no delivery: due-item latency remains bounded below by the user's next visit, and that bound is the
honest promise. A background scheduler stays out of scope for the reason stated above — it would make
the memory layer an actor, and actors need delivery guarantees, idempotency, retries and defined
behaviour when they are wrong at 3 a.m. If it is ever built it belongs in the host, with the library
supplying the query and at most a sink interface.

Premature surfacing is held at zero **structurally** — the window is `(since, now]` on the valid-time
clock — with a live-graph test named for it. It is off by default, gated additionally on
`ValidTimeMode.Current`, and costs no schema at all.

### 4.5 Meta-memory

**Answers:** *How much should I trust what I just recalled — and do I actually know this, or did I
merely find something nearby?*

**Fails without it.** An agent is asked for a customer's contract renewal date. Retrieval returns
three loosely related items at similarity 0.42, and the agent confidently synthesises a date. The
correct behaviour was "I don't have that" plus a tool call.

The frustrating part is that **every input needed to make that call is usually computed and then
thrown away**: the per-item similarity scores, the candidate count before filtering, whether the
query's key terms even existed in the system's relation vocabulary. Meta-memory is very often not a
missing capability but a discarded one. That is exactly its status here
([§6.5](#65-meta-memory--substrate-only)).

The second failure shape is negative evidence. If the audit trail records only hits — and most do,
because the audit row is written inside the query that matched a node — the system can never learn
**which questions it repeatedly fails**. The misses are the roadmap, and they are usually unrecorded.

**When it is the wrong tool.** Over-application is hedging. An agent that reports uncertainty on
every recall is unusable. Calibration only pays if it **changes behaviour at a threshold**: ask a
clarifying question, call a tool, decline. Confidence that never crosses a decision boundary is UI
decoration.

A related anti-pattern: a trust level used only to *bypass* a check is an allowlist wearing
meta-memory's clothes. Trust has to be able to act as a **floor** and not only as a fast path, or the
ordering on the trust enum is unexercised.

**How you would know it works.** **Selective prediction.** Plot task accuracy against the system's
own confidence and check monotonicity; compare the top-half-confidence slice against the bottom half.
If they are equal, the confidence number is noise. Then the sharper metric: **abstention precision**
— of the answers the system declined to give, what fraction would have been wrong? Above base rate
means calibration is real.

### 4.6 Agent-episodic memory (reasoning traces)

**Answers:** *Have I attempted something like this before, and how did it go?*

**Fails without it.** An agent reconciling a data export. Last week: tool A, rate limit at 10,000
rows, worked around by chunking, eight minutes lost. That episode is invisible to every other memory
type — it is not a fact about the world (semantic), the user never saw it (episodic), and it was
never generalised (procedural). Without a trace layer the agent pays the same eight minutes again.

What makes traces distinct: they record **the agent's own behaviour, including its failures**, and
the failures are the highest-value records, because they are the only ones that say what *not* to do.

**When it is the wrong tool.** As a substitute for semantic memory. A trace answers "how did that
go," never "what is true." Retrieval by task similarity surfaces *trajectories*, and a trajectory
rendered into a context window is narrative — expensive per token and low in factual density. Traces
are also the highest-volume writable memory (a row per step, per tool call) and the fastest to go
stale, since they are pinned to a tool surface that changes.

**The specific trap.** A trace layer without a captured outcome signal is worse than none. If the
recording API cannot express success — typically because the completion call has no such parameter —
every trace is unlabeled. Downstream, unlabeled usually renders as *failed*, so the model is shown a
wall of failed precedents; and filtering to successes returns nothing at all. Compounding it, if
retention evicts by recency alone, good traces are deleted alongside the noise. **Any promotion path
needs a matching exemption in the eviction path.** This library has the first half of that trap
today; see [§6.6](#66-agent-episodic-reasoning-traces--built-wired-measured-in-part).

**How you would know it works.** **Precedent lift**: split tasks by whether a trace above the
similarity threshold was retrieved, and compare steps-to-completion and failure rate across the
split. Prerequisite metric, checked first: **outcome-label coverage** — the fraction of stored traces
carrying a non-null success value. And a blunt one worth running before any of this: *does your
evaluation corpus contain traces at all?*

---

## 5. Cross-cutting properties

These separate a memory system from a store. None can be added later without rewriting the read path.

### 5.1 Provenance

*Why do I believe this?* Provenance is what makes a memory system auditable, correctable, and
evaluable. Without it you cannot show a user where a claim came from, cannot retract everything
derived from a poisoned source, and cannot measure extraction quality at all.

**Resolution is the entire game.** A provenance edge linking a fact to *the batch it was extracted
from* is not provenance; it is a receipt. If each fact points at a dozen source messages, then any
metric of the form "was this extracted from the right message?" is satisfied by construction and can
never fail.

Provenance must also name the **extractor**, not just the source. When you change extraction models,
the question you need to answer is "which of my beliefs came from the model I no longer trust?"

> **Our status.** `EXTRACTED_FROM` is written for facts, entities and preferences — broader label
> coverage than a message-only edge — but at **batch resolution**. A single
> `extraction.SourceMessageIds` list is captured once per extraction call
> ([`PersistenceStage.cs:138`](../src/AgentMemory.Core/Extraction/PersistenceStage.cs)) and applied
> to every item produced by that call (lines 278, 304, 425, 441, 572). Measured over the evaluation
> corpus, a fact links to a mean of 12 source messages, maximum 30. Any gold-coverage metric derived
> from that edge cannot fail. This is a known defect, not a design choice.

### 5.2 Forgetting and decay

Forgetting is not a storage optimisation — see position 4 in [§3](#3-what-makes-a-memory-system-great).
The activation shape that works combines a prior with usage and time. The **log damping is
load-bearing**: linear reinforcement produces a rich-get-richer loop in which whatever ranked highly
once ranks highly forever.

A warning about the reinforcement signal itself: **usage counts derived from your own retrievals are
self-confirming.** "This item was surfaced often" measures your ranker, not the world.

> **Our status.** The retention score is
> `confidence + min(AccessBoostFactor × ln(1 + access_count), MaxAccessBoost)` attenuated by an
> exponential with a 30-day half-life
> ([`MemoryDecayOptions.cs`](../src/AgentMemory.Abstractions/Options/MemoryDecayOptions.cs);
> `DecayQueries.cs`). The damping and the cap were added deliberately: the boost was linear and
> undamped until a bug fix, which let one recall hold a memory above the prune threshold permanently.
> Pruning is non-destructive by default and runs only when explicitly invoked — there is no
> auto-prune-on-extraction. Decay and access tracking cover `Entity`/`Fact`/`Preference` only
> ([`MemoryNodeKind.cs`](../src/AgentMemory.Abstractions/Domain/MemoryNodeKind.cs)); reasoning traces
> receive neither.
>
> **Forgetting is now sayable (30.8, `RecallOptions.LegibleForgetting`, off by default).** It used to
> be invisible: decay pruned, recall returned less, and the agent answered as though it had never
> known — indistinguishable, to the person asking, from never having been told. A system whose gaps
> all look like the same gap cannot be corrected by its user, because they do not know there is
> anything to re-supply. On a recall whose fact section comes back empty from a search that ran, one
> probe reports a **summary** of what was let go — topic, count, dates — and never the content, since
> rendering that would undo the forgetting.
>
> This required distinguishing two states that were previously identical in every query: the prune now
> stamps `invalidated_reason = 'decay'`, and supersession deliberately stamps nothing. A superseded
> fact was **replaced**, not forgotten, and its replacement is live and should be answering the
> question — reporting it as lost would be wrong in the direction that misleads.

### 5.3 Contradiction handling

A store appends. A memory system reconciles. A write has four possible dispositions: **add, update,
no-op, invalidate-the-predecessor.** A system supporting only "add" will, within a year, hold "the
user lives in Berlin" and "the user lives in Lisbon" with equal standing, and return whichever
happens to embed closer to the query.

State the limit honestly: detecting contradiction requires knowing that two statements are about the
same thing *and* are mutually exclusive. Same-subject/same-predicate over a normalised vocabulary is
the tractable case, and it is not most cases.

> **Our status.** Contradiction resolution is non-destructive: the losing fact is stamped with
> `invalidated_at` *and* `valid_until` in one `SET` and linked to the winner by `SUPERSEDED_BY`
> ([`FactQueries.cs`](../src/AgentMemory.Neo4j/Queries/FactQueries.cs), `Supersede`). Nothing in the
> memory path uses `DETACH DELETE` on a superseded fact. Supersession is implemented for
> `Fact → Fact` and `Preference → Preference`. Re-asserting a fact clears `invalidated_at`, so a
> present-time positive assertion restores live recall (`FactQueries.Upsert`, `UpsertBatch`).
>
> **Recognising a change of mind** (opt-in, `ExtractionOptions.SupersedeReplacedFacts`) goes beyond
> same-subject/same-predicate. A new value replaces every present-state form of a single-valued
> relation ("works for" replaces "works at"); a stated age and a `favourite <thing>` are single-valued;
> an event states the state it entails ("moved to Copenhagen" also writes "lives in Copenhagen"); and
> with `LlmExtractionOptions.MarkCorrections` the extractor marks what a correction replaces ("actually
> Arcade Fire, not Radiohead"), so a preference or a plan, which has no single-valued relation, is closed
> too. Within one extraction the current value is decided once (the last said that was not corrected
> away; of dated values, the latest by date). Supersession replaces only a value that holds now: an
> ended value is history and a not-yet-begun one is a plan, so neither replaces nor is replaced.
> Relationship edges end (`valid_until`) when a single-valued relation is replaced. Mirrored-edge cleanup
> requires a confirmed fact closing; declined corrections continue to support their edges. A withdrawn
> plan's source event date stays live while any incoming edge still refers to the event. These guards
> are covered by deterministic tests, including partial success and declined repository operations.
> Judge-based closings also reject non-finite scores and values outside `[0, 1]`, including host-model
> fallback scores. Corrected-name propagation stops for a name pair when its entity merge is declined;
> it does not retire the source or restate its facts. These safeguards are BUILT and tested locally;
> they do not establish model quality or calibrated confidence.
> Known limits: a fact
> has one validity window, so a value said again after it was replaced keeps its earlier end; and a plan
> that begins does not yet hand over. Detail in
> [`architecture.md` §3.2.7](architecture.md#327-valid-time-recall-and-prospective-memory-gating).

### 5.4 Isolation

Not a security afterthought; a **correctness property**. Cross-owner leakage in a memory system is
worse than in a database, because the leaked content is injected into a model's context and restated
in the assistant's own voice as something it knows.

Three levels get conflated and should not be: **owner** (whose), **store/tenant** (which
application), **session** (which conversation). They are not a clean hierarchy — a fact should
outlive its session, a preference should cross sessions but never owners.

**The most under-appreciated failure mode in the field:** isolation implemented as a **post-filter on
a global vector search silently destroys recall.** Ask the index for a global top-K, drop everything
the querying owner does not own, and the owner's effective K is divided by the number of tenants
holding similar content. The query succeeds. No error is raised. The tests pass.

> **Our status — this is measured, and it is the most important number in this document.**
> Neo4j's vector index is global, so an owner filter can only be applied *after* the index has chosen
> its top-K. Measured on 2026-08-10 against a sealed 50-question base: 26,236 facts across 50 owners,
> with an over-fetch of `max(limit×5, limit+50)` = **60** candidates at `MaxFacts = 10`. Probing with
> each owner's own message, the owner's own facts inside that global top-60 came to a **mean of 7,
> minimum 1** — 88% of the budget consumed by other tenants — and one real question retrieved
> **zero** from a graph holding 504 of its own facts, all live, all embedded, all above the
> similarity floor. Full write-up in
> [`OwnerVectorOverFetch.cs`](../src/AgentMemory.Neo4j/Repositories/OwnerVectorOverFetch.cs).
>
> **Isolation itself was never in question — no foreign row is ever returned.** What degrades
> silently is *recall*, and it degrades further with every tenant added. The escalation has been
> superseded twice since this was first written. The original bounded escalation (one wider retry,
> capped at 2,000, only when the first scoped pass returned **zero**) gained, in 1.4.1, a final
> owner-scoped similarity scan reached when the indexed search and its widened retry both return
> nothing — the 2,000-row ceiling was measured to matter: at 4,000 competing rows 1.4.0 returned 0 of
> 4 and 1.4.1 returns 4 of 4 (CHANGELOG 1.4.1). And the original rationale — that a
> short-but-non-empty result still answers the question while zero is total failure — was measured
> false: one question returned 2 facts from a 710-fact graph with the answer present and was answered
> wrongly, so [Unreleased] adds the opt-in `MemoryOptions.RescueShortOwnerResults` (with
> `SkipEscalationWhenOwnerHasNoRows` to skip escalating when the owner has nothing to find).
>
> Note the contrast: the fulltext retriever applies its owner `WHERE` *before* `LIMIT`
> ([`FulltextRetriever.cs`](../src/AgentMemory.Neo4j/Retrieval/Internal/FulltextRetriever.cs)), so it
> cannot starve. The starvation is specific to the vector index, which cannot pre-filter on a
> property.

### 5.5 Temporal validity

Two clocks, genuinely different:

- **Valid time** — when the fact holds in the world.
- **Transaction time** — when the system believed it.

"The user's address as of June 1" and "the address as our system knew it on June 1" are different
questions, and only the second reconstructs why the agent did what it did. **Transaction time is the
one you cannot skip**, because it is the debugging axis; valid time is the one that makes the memory
*correct*.

Two traps, both common enough to check for by default:

- **Valid time honoured only on the time-travel path.** If ordinary recall filters on "not
  invalidated" but not on "currently valid," a fact with a future validity start is returned today
  and a fact whose validity expired is returned forever. The property exists, the index exists, the
  tests pass, and the semantics are absent. **Read the live query, not the schema.**
- **No writer ever populates it.** A temporal model is only as good as its most careless write path.

> **Our status — both traps now have opt-in remedies.** The transaction clock is enforced everywhere:
> live fact search filters `node.invalidated_at IS NULL`
> ([`FactQueries.SearchByVector`](../src/AgentMemory.Neo4j/Queries/FactQueries.cs)), and
> `RecallAsOfAsync` reconstructs prior belief across entities, facts, preferences and traces.
> The valid-time clock is honoured on the as-of path
> ([`TemporalQueries.SearchFactsAsOf`](../src/AgentMemory.Neo4j/Queries/TemporalQueries.cs)) and now,
> opt-in, on the live path too: `RecallOptions.ValidTime = ValidTimeMode.Current` applies the
> `valid_from`/`valid_until` clauses on **both** live fact paths — indexed and owner-scoped fallback —
> and defaults to `Ignore`. The writer exists as well: `TemporalValidityMode.Extract` (1.4.0)
> populates the fields, and its prompt deliberately tells the model to *omit* validity rather than
> guess it, because a fabricated `valid_until` deletes a memory from every future answer.
> Supersession stamps `valid_until` as it closes a fact. `Preference` still carries no valid-time
> window at all ([`TemporalQueries.cs:76-77`](../src/AgentMemory.Neo4j/Queries/TemporalQueries.cs)).
>
> **Dates reach the prompt, at the precision they were stated.** Storing a date was not enough: in
> simulated conversations the date of a move was stored and the agent answered "I don't have the
> date", because facts rendered as `subject predicate object` only. A fact now keeps how precisely each
> date was stated (`DatePrecision`: year, month, day, instant; stored as `valid_from_precision` /
> `valid_until_precision`), and every renderer applies one rule: `(since 2024-03)`, `(until 2027-06)`,
> `(2024 to 2027)`, never a day nobody said. A recalled turn from another session carries its day
> (`[2026-09-20] I went hiking yesterday.`), so its "yesterday" can be resolved. `IncludeDates` is **on
> by default** on every renderer (Agent Framework `ContextFormatOptions`, Core
> `MemoryContextFormatterOptions`, Semantic Kernel `MemoryRecallSecurityOptions`,
> `WorkingMemoryOptions`). Under `TemporalValidityMode.Extract` each turn reaches the extractor with its
> timestamp, so "in April", said in September, is resolved against the right year.
>
> **An event carries the day it happened.** Under `TemporalValidityMode.Extract` a one-off event that
> already happened ("yesterday I went hiking") is stored with `Fact.OccurredOn` / `OccurredOnPrecision`
> (`occurred_on`) instead of a validity window, and renders `(on 2026-09-26)`. Before, the day was
> written as `valid_from` alone, which read "since", or as a one-day window, which dropped the event from
> the profile block the day after.
>
> One shipped default also moved on measurement: `MemoryOptions.TemporalQueryClocks` now defaults to
> `ValidTimeOnly`
> ([`MemoryOptions.cs:213`](../src/AgentMemory.Abstractions/Options/MemoryOptions.cs)), implementing
> finding 2 of the internal per-memory-type failure analysis —
> the both-clocks default silently empties recall on any store whose `created_at` is import time,
> which is every backfill and every history import.

**A caveat on the benchmark's temporal number.** LongMemEval's temporal score (18/21 structured)
measures whether date *strings* survive into the prompt, not the two-clock machinery: the prepared
corpus stamps messages with synthetic ~1970 ordering keys and facts with the 2026 ingestion clock, so
enabling temporal query resolution against it would *empty* the context rather than help
(the internal per-memory-type failure analysis, finding 1 —
the ablation died for free). The same analysis produced the `TemporalQueryClocks = ValidTimeOnly`
default above. This is the same metric-substitution trap this document warns about for procedural
memory ([§4.3](#43-procedural-memory)), one level deeper.

### 5.6 Retrieval budget

Four consequences of position 1 in [§3](#3-what-makes-a-memory-system-great):

1. **Every memory type is a claimant on a shared channel** unless you give it its own.
2. **Rerankers reorder survivors.** Fix the recall ceiling first.
3. **Budgets must be per-section and truncation must be visible.** "40 preferences truncated to 5" is
   information the caller needs. Silent dropping is how a memory system loses the one item that
   mattered and never finds out.
4. **Diversity beats similarity at the margin.** Five near-identical restatements of one fact are one
   fact occupying five slots.

> **Our status.** Budgets are per-section and configurable:
> [`RecallOptions`](../src/AgentMemory.Abstractions/Options/RecallOptions.cs) — `MaxRecentMessages 10`,
> `MaxRelevantMessages 5`, `MaxEntities 10`, `MaxRelationships 0`, `MaxPreferences 5`, `MaxFacts 10`,
> `MaxTraces 3`, `MaxGraphRagItems 5`, `MinSimilarityScore 0.7`. There are **six vector indexes**, each with its own
> independent budget: `message`, `entity`, `preference`, `fact`, `task` (traces), and
> `reasoning_step` ([`SchemaQueries.BuildVectorIndexes`](../src/AgentMemory.Neo4j/Queries/SchemaQueries.cs)).
> That per-index separation is why the crowding in [§5.4](#54-isolation) is a *fact-channel* problem
> rather than a global one — but it also means a capability that writes more `:Fact` rows makes the
> already-starved channel worse.
>
> **Shared knowledge is a claimant with its own budget.** A large shared corpus (a book, a catalogue,
> a manual, stored with no owner) competed with a person's own memories for the same top k and won by
> numbers: measured on four embedding models, shared items took 7 to 8 of 10 fact slots on questions
> about the person. `MemoryOptions.SharedRecallBudget` (**default 3**; `null` keeps one budget; a store without shared memory is not searched for it)
> searches the owner's own rows and the shared rows separately, and the renderers show owner-less
> entities, facts, preferences and relationships under a "shared knowledge, not about the user" label
> instead of as the person's own. Own top k plus shared top 3 cut shared items per question from 7.6 to
> 3.0 with every answer kept or better, on every model tested.
>
> Two honest qualifications:
> - **All four memory-path rerankers ship off.** The default profile is `MemoryProfile.Parity` ⇒ recency
>   weight 0 and structural γ 1.0 ⇒ semantic-only ranking
>   ([`MemoryRankingOptions.cs`](../src/AgentMemory.Abstractions/Options/MemoryRankingOptions.cs)).
>   BUILT and WIRED; not enabled by default; not measured. A second pair —
>   `NodeDistanceReranker` and `MentionFrequencyReranker` — spent months as this document's own
>   signature failure mode, on its own subject matter: full unit suites, documented flags
>   (`MemoryOptions.NodeDistanceReranking` / `MentionFrequencyReranking`), and **zero DI
>   registrations**, so the flags described behaviour no consumer could obtain while Phase 10 was
>   recorded complete. They are now registered
>   ([`ServiceCollectionExtensions.cs:92-104`](../src/AgentMemory.Neo4j/Infrastructure/ServiceCollectionExtensions.cs)),
>   gated at rerank time on the flags, both default `false`, still unmeasured — BUILT and, at last,
>   WIRED.
> - **Reciprocal-rank fusion and BM25 exist on a different channel.** `HybridRetriever` (RRF, k=60)
>   and `FulltextRetriever` serve the optional GraphRAG document source, over a host-configured index
>   (`GraphRagOptions.IndexName` / `FulltextIndexName`), not over `Fact`/`Entity`/`Preference` nodes.
>   Separately, the bootstrapper creates three fulltext indexes (`message_content`, `entity_name`,
>   `fact_content`) that **no query in `src/` references**. Lexical retrieval is not fused into
>   long-term memory recall today.
> - `RecallResult` reports `TotalItemsRetrieved` and `Truncated`, but truncation is not reported
>   per section ([`RecallResult.cs`](../src/AgentMemory.Abstractions/Domain/Context/RecallResult.cs)).
>
> Configuration reachability has also improved: `MemoryOptions` now exposes ten settable scalar
> options (`EnableGraphRag`, `RescueShortOwnerResults`, `NodeDistanceReranking`,
> `MentionFrequencyReranking`, `DeferAccessTracking`, `ConfidenceReinforcementAlpha`,
> `ResolveTemporalQueries`, `TemporalQueryClocks`, `OmitEmbeddingsFromRecall`,
> `SkipEscalationWhenOwnerHasNoRows`) while nested option objects stay init-only by design, and
> `MemoryOptions.Recall` is now the application-wide default for any `RecallRequest` that does not
> supply its own options
> ([`MemoryOptions.cs`](../src/AgentMemory.Abstractions/Options/MemoryOptions.cs);
> `MemoryContextAssembler`) — previously a host's configured recall budgets were silently ignored on
> that path.

**A closing measured note: on the benchmark corpus, the budget is no longer what binds.** Realised
gold-session coverage on the accepted 50-question runs is **0.965 (structured) / 0.980 (hybrid)**,
with 94–98% of questions already at 1.00 and nothing truncated on any question
(an internal corpus-design assessment). Accuracy
against coverage is a step, not a slope: 100% at coverage ≥ 0.75, collapsing to 22.7% in the
0.50–0.74 band — completeness is worth ~80 points, and the system does not enter the regime where it
loses them. This is why nine quality experiments (~1,800 calls) moved nothing: six architectural
candidates were eliminated because the instrument has been out-run, not because memory stopped
mattering (the internal quality-experiment retrospective).
The costed way to make retrieval measurable again is a pre-registered budget sweep on the frozen
corpus — a ranking instrument only, never quoted as accuracy — and it should not run until there is a
candidate worth ranking. Cross-referenced from [§8.6](#86-isolation-pushed-into-the-index), which this
finding qualifies.

### 5.7 Association

Human memory is associative: one thing brings back what it is linked to. In AgentMemory **the structure is the
graph**, and every link is stored as a relationship:
- who a fact is about (`ABOUT`, written under `LinkFactsToEntities`);
- how people and things relate (`RELATED_TO`, with the relation as `relation_type`);
- what replaced what (`SUPERSEDED_BY`);
- where a memory came from (`EXTRACTED_FROM`, to the message).

**Recall follows the graph one hop, and only when asked.** With `RecallOptions.MaxRelationships` above `0`, live recall
adds the relationships of the recalled entities, and of the entities the recalled facts name. The second half lets a
question about "my manager's husband" reach the husband through the manager (`MemoryContextAssembler`,
`GetRelationshipsAroundAsync`). The default is `0`; the Conversational preset sets `5`. Turning relationships on costs
one extra read per recall; following the facts' names costs none beyond it, because they ride that same query.

**Not built:** spreading activation (activation flowing along edges and weakening per hop) and session priming (what
the last turns touched ranking higher in the next recall). Both are planned as a module once modules can own schema.

---

## 6. Our coverage today

### 6.0 What the benchmark measured

Until this subsection existed, the MEASURED cells in the table below pointed at nothing — a label
whose number is never stated undercuts this document's own thesis. These are the published numbers,
with the rules for citing them.

**The bands.** On LongMemEval-S (50 questions), **structured memory scores 76.0–90.0% and hybrid
84.0–90.0%** across two accepted runs of the same configuration — bands, not points: structured moved
14 points between accepted runs, so any single-number claim is unsupported
([`longmemeval-results.md`](performance/longmemeval-results.md)). The controls bound it: no-memory **0%**
(0/19 over two runs), full history **80–100%** at about **122,000 tokens/question** (another sample) against
structured's 403 — the full-history band reached at about 1/300th of the answer prompt (both estimated as
characters ÷ 4; corrected 6 November 2026 from "122,605" and "1/304th"). Raw scored 90.0%, but on one run, a
different corpus, and a harness-rejected attribution check, so it carries an asterisk.

**Per type, on the most recent accepted run:** semantic **25/25 (100%)** structured; temporal
**18/21 (85.7%)** — the one type with a measured ±0.0 band across runs; episodic **2/4 at n=4** —
not measurable at that sample size; and metamemory (abstention) **18/20 (90%)** on a separate
20-question sample ([`longmemeval-results.md`](performance/longmemeval-results.md) §3). **Cite the band
and the n, never the point.**

**The oracle-impossible set.** Four questions are wrong 8/8 with perfect context — handed exactly the
evidence the dataset says answers them, no retrieval involved: `352ab8bd`, `58470ed2`, `7a8d0b71`
(all single-session-assistant) and `bf659f65` (multi-session)
(the internal quality-experiment retrospective §2.1;
[`longmemeval-results.md`](performance/longmemeval-results.md) §5). No memory system can reach them, so
every run now reports a **raw** and an **improvable** denominator side by side (90.0% vs 91.8% on the
latest run), with the excluded ids, their evidence, and a contradiction flag that fires if one is
ever answered correctly. For this document's episodic story the relevant one is `352ab8bd`: adjusting
for it, episodic improvable is 2/3 structured and 3/3 hybrid — which is n=3 and therefore still not a
story.

**Why every number is a band.** The answer model runs at temperature 1.0 — this deployment
hard-refuses any other value (HTTP 400 `unsupported_value`), verified in the
`answer-determinism-*.json` artifacts under [`artifacts/evaluation/`](../artifacts/evaluation/). One
question answered repeatedly returned **19 distinct texts in 24 calls**; passing a seed cut that to 8
of 24 — "partially pinnable": the provider honours the option without guaranteeing it. The seed is
therefore wired as an opt-in that narrows the noise band and does not license calling a run
reproducible. 13 of 14 verdict flips across constant-configuration repeats occurred with **identical
retrieved items**, so a meaningful share of the noise band is the answer call, not memory
(the internal quality-experiment retrospective §2.2).

The honest table. Read the status column strictly. The **layer** column is the product vocabulary from
[§2](#2-two-vocabularies-three-memory-layers-six-memory-types), so a reader who arrived with those
words can find their way in.

| Type | Layer | BUILT | WIRED | MEASURED | One-line summary |
|---|---|---|---|---|---|
| **Semantic** | long-term | yes | yes | yes — 100% structured at n=25 ([§6.0](#60-what-the-benchmark-measured)) | Full pipeline: `Entity`/`Fact`/`Preference`, bitemporal, decay, owner isolation, supersession. |
| **Episodic** | short-term *and* long-term | yes | yes (default off) | yes, with a caveat | Capture, retrieval share, cost and retrievability measured 2026-08-10/11 ([§6.2](#62-episodic-memory--built-wired-measured-default-off)); the benchmark's per-type split is n=4 and not measurable at that size ([§6.0](#60-what-the-benchmark-measured)). |
| **Procedural** | reasoning (promoted traces) | yes | yes (opt-in filter) | yes — one discriminating task | `TraceKind.Procedure`: promoted, retrievable, prune-exempt. The rail task saves one tool call on every attempt after the first. [§6.3](#63-procedural-memory--built-wired-measured-one-discriminating-task) |
| **Prospective** | *none* (properties in long-term) | expression + gating + query-triggered firing | yes (all opt-in, default off) | at the oracle only | `TemporalValidityMode.Extract` writes the window; `RecallOptions.ValidTime` gates live recall; `RecallOptions.ProspectiveFiring` volunteers due/expiring facts by time alone. Nothing is **wall-clock**-triggered. [§6.4](#64-prospective-memory--expression-gating-and-query-triggered-firing-all-opt-in) |
| **Meta-memory** | *none named* (substrate in long-term) | substrate + diagnostics | partial | abstention 18/20 (90%) | Confidence, decay, access tracking, read audit, trust levels; misses are now observable via section diagnostics and the empty/short counters. [§6.5](#65-meta-memory--substrate-only) |
| **Agent-episodic (traces)** | reasoning | yes | yes (defaults off in the MAF adapter) | partially — via the procedural harness, not the benchmark | Full graph + retrieval + budget, and **no automatic producer**. The LongMemEval corpus still contains no traces. [§6.6](#66-agent-episodic-reasoning-traces--built-wired-measured-in-part) |

Two rows are worth reading twice. **Episodic** is the only type split across two layers, and the split
misroutes its own flagship question ([§2.3](#23-where-the-mapping-is-imperfect)). **Prospective** and
**meta-memory** still have no product layer at all — which is precisely why this document keeps a
second vocabulary. Procedural left that list in the [Unreleased] work: it now lives inside the
reasoning layer as a promoted trace.

### 6.1 Semantic memory — BUILT, WIRED, MEASURED

**Layer:** long-term. The only type with end-to-end coverage.

**The number behind the label:** structured **25/25 (100%)** on the most recent accepted run, hybrid
22/25 (88%) — per-type split and citation rules in [§6.0](#60-what-the-benchmark-measured)
([`longmemeval-results.md`](performance/longmemeval-results.md) §3).

- Node kinds: `Entity`, `Fact`, `Preference` —
  [`MemoryNodeKind.cs`](../src/AgentMemory.Abstractions/Domain/MemoryNodeKind.cs).
- Facts are subject–predicate–object with canonical `*_key` forms; the merge key is
  `{subject_key, predicate_key, object_key, owner_key}` on both the single and batch write paths, so
  a re-extracted triple collapses onto the existing node instead of creating a duplicate
  ([`FactQueries.Upsert`, `UpsertBatch`](../src/AgentMemory.Neo4j/Queries/FactQueries.cs)).
- Recall is vector search over `fact_embedding_idx` / `entity_embedding_idx` /
  `preference_embedding_idx`, owner-scoped, with the post-filter caveat of [§5.4](#54-isolation).
- Two optional completeness levers, both off by default and documented in place:
  `ExpandFactsByPredicate` (returns every fact sharing a top-K hit's canonical predicate, so an
  aggregation question is not silently answered from four of five matching facts) and
  `ResolveQueryRelations` (expands on the relations the query text itself names).
- **Relationships reach the prompt** when asked for: `RecallOptions.MaxRelationships` (default 0)
  reads the live relationships touching the recalled entities in one query and both renderers show
  them as `Rosa — best friend → Carmen`. Before, a relationship had no section in the recalled context,
  so "Carmen is my best friend", stored as an edge, never reached the agent. Live recall only.
- **Whose memory a statement is.** With `LlmExtractionOptions.OwnPreferencesOnly` (opt-in) a
  preference is only the user's own stated taste; someone else's taste is a fact about them, and a
  request is not a preference. A shared (owner-less) write stores no preferences at all. Once the
  user's name is known the speaker is stored as that person, never as an entity called "user", and a
  question's presupposition ("When did I move to Lyon?") is not stored as a statement.
- An object the model wrote twice is stored once: "Daniel | is a chef | chef" is trimmed at write to
  read "Daniel is a chef".
- Relation vocabulary is canonicalised: the measured graph holds `planned` (839 facts) and `plans`
  (14) as separate predicate keys, which is why matching is on `predicate_key` and never on raw text
  ([`MemoryRelationLexicon.cs`](../src/AgentMemory.Core/Memory/MemoryRelationLexicon.cs)).
- Per-phase cost is measured and reproducible — see [`performance/`](performance/README.md). Recall
  and ingestion are reported separately, never as a single "memory overhead" figure.

### 6.2 Episodic memory — BUILT, WIRED, **MEASURED** (default off)

> **Measured 2026-08-10.** Capture: `Utterance` added 3,048 relations, raising total facts 42%
> (25,668 → 36,489) with no cannibalisation of user-centric facts. Retrieval: **935 of 2,898 retrieved
> facts (32.3%) were episodic, across 33 of 50 questions** — and retrieval slightly *under*-selects
> them (32.3% retrieved vs 36.3% present), so the crowding comes from capture, not from a ranking
> bias. Cost: semantic facts retrieved fell ~29%, and answer prompts grew **+23.1% in tokens for only
> +3.8% more items**, because the retrieval budget is counted in *items* and an utterance is a wordier
> fact than a preference.
>
> **Accuracy did not move**, and LongMemEval structurally cannot show otherwise: it asks what the
> *user* said and did, so episodic recall can only ever be charged for and never rewarded. That is why
> the default stays `Ignore`. Verified reaching the model, not merely the context object — prompts
> grew 6,621 → 8,153 characters with `truncated = 0/50`.
>
> Marker check: `assistant` appears as a fact subject 13,251 times under `Utterance` and **17 times
> (0.07%) under `Ignore`**, so the signal is not an artefact of the counting rule.
>
> **Retrievability, measured 2026-08-11:** querying each episodic fact with its own embedding under
> its owner's scope returns it **200/200 (100%)** — identical to the semantic control. So episodic
> memory, once stored, is **fully reachable**; its 32.3% share of the retrieval budget is *competition
> for slots*, not difficulty being found. The same probe measured the owner receiving a mean of
> **14.4 of 60** global candidates.

**Layer:** short-term *and* long-term — the only type split across two, and the split misroutes its own
flagship question ([§2.3](#23-where-the-mapping-is-imperfect)).

Messages and conversations have always been stored in the short-term layer; what was missing was
*extraction from the assistant's turns*, and therefore any record of what the agent itself said or
proposed. That mechanism landed in the **long-term** layer, as ordinary `:Fact` rows.

- [`AssistantContentMode`](../src/AgentMemory.Abstractions/Options/AssistantContentMode.cs) —
  `Ignore` (default), `Utterance` (record the act: `assistant | recommended | X`), `Fact` (record the
  claim as an ordinary world fact).
- **WIRED**: settable via `LlmExtractionOptions.AssistantContent`; the instruction is authored once in
  `ExtractionPromptSemantics.AssistantContentInstruction` and consumed by all three LLM extractors
  (`LlmFactExtractor`, `LlmUnifiedMemoryExtractor`, `LlmMultiSessionUnifiedMemoryExtractor`); the
  evaluation CLI exposes `--assistant-content ignore|utterance|fact`.
- The default returns the **empty string**, not a "neutral" instruction, so the prompt is byte-identical
  to before the option existed. Prompt bytes are a measured variable in this project's cost accounting.
- **MEASURED** — the block at the top of this section is the record: capture, retrieval share, cost
  and retrievability were all run with `Utterance` on 2026-08-10/11, and CHANGELOG 1.4.0 carries the
  same numbers under "measured before being recommended". On the benchmark's own per-type split,
  episodic is 2/4 structured and 3/4 hybrid at n=4 — not measurable at that sample size; after
  excluding the oracle-impossible `352ab8bd` ([§6.0](#60-what-the-benchmark-measured)) it is 2/3
  versus 3/3, which is n=3 and still not a story.
- Known hazard before enabling `Fact`: trust is stamped per extraction *request*, not per message
  ([§6.5](#65-meta-memory--substrate-only)), so model-generated claims would be written as `UserProvided`.

### 6.3 Procedural memory — BUILT, WIRED, MEASURED (one discriminating task)

**Layer:** reasoning, as **promoted traces**. An earlier revision of this section said there was no
procedural concept anywhere in the domain — no node label, no property, no option, no vocabulary
entry. The grep that once returned nothing now returns plenty: `TraceKind`, `PromoteAsync`,
`proceduresOnly`, `ContextFormatOptions.IncludeTraceOutcomes`, `ProcedureTrustClause`.

**What shipped** — the exact design [§8.2](#82-procedural-memory-as-trace-promotion) prescribed:

- A reasoning trace can be promoted to a procedure: `TraceKind` (default `Episode`), a **real
  filterable property** rather than a `Metadata` entry, seekable via `trace_kind_idx` (migration
  `0011_trace_kind.cypher`).
- Retrieval through the opt-in `proceduresOnly` recall filter, which defaults to `null`/inactive so
  the emitted Cypher for existing callers stays byte-identical.
- **Exempt from retention pruning** — the load-bearing part: `PruneSessionTraces` evicts by age
  alone, so without the exemption promotion would delete exactly what it exists to keep. Shipped
  NULL-safe in both directions
  ([`ReasoningQueries.cs:138-147`](../src/AgentMemory.Neo4j/Queries/ReasoningQueries.cs)).
- Rendered with its `Outcome` under `ContextFormatOptions.IncludeTraceOutcomes`, with
  `ProcedureTrustClause` resolving the issue-#92 conflict in which the shipped prompt told the model
  to ignore recalled procedures.

**Measured** ([`procedural-benefit-result.md`](performance/procedural-benefit-result.md)): on the rail
task, **one tool call saved on every attempt after the first** against a 0.00-noise control
(procedures 5.2 vs control 6.0 mean tool calls, 100% completion on both arms; witness
`proceduresInContextPerAttempt = [0,1,2,3,3]`) — an existence proof, not an effect size. Of three
tasks attempted, **only rail discriminates**: the incident task was solved cold by the control —
hence the fifth validity rule, *the convention must be arbitrary, not merely enforced* — and the
archive task exposed that promotion stores the exploration, not the solution: 12 of its 16 promoted
calls were decoys.

**Retrieval precision is separately instrumented**
([`procedure-retrieval-precision-result.md`](performance/procedure-retrieval-precision-result.md)): at
the shipped `MinSimilarityScore` of 0.7, procedure retrieval **never abstains** — thresholds
0.00–0.86 are all identical — and the knee is **0.92** (wrongRate 5%, precision-when-answering
92.3%), so procedures need their own, much higher threshold than facts.

**Two shipped bugs the instrument found on first run belong in the record:** promotion had *never
worked* — `PromoteAsync` wrote `'Procedure'` while every filter compared `'procedure'`, fixed
2026-08-14 with `toLower`-normalised Cypher so pre-fix rows work without migration — and the
owner-scoped fallback scan crashed on any success-filtered search.

The substrate that predated all of this is still there and still relevant: the ordered-step ReAct
representation, the `:Tool` reliability prior, the `DetectLongTraces` detection hook, and
`reasoning_step_embedding_idx` — a provisioned, dimension-matched vector index that **nothing
populates automatically and no query reads** — a retrieval channel already paid for.

### 6.4 Prospective memory — expression, gating and query-triggered firing (all opt-in)

**Layer:** none as a node kind. The `valid_from`/`valid_until` properties live on long-term `Fact`
rows; nothing else does. `planned` is still not a schema element — it is an emergent predicate
produced by extraction (839 facts in the measured graph), treated like any other relation.

Of [§4.4](#44-prospective-memory)'s three mechanisms, **all three now exist in some form, every one
opt-in and off by default**:

- **Expression** is written by `TemporalValidityMode.Extract` (1.4.0). The prompt deliberately tells
  the model to *omit* validity rather than guess it, because a fabricated `valid_until` deletes a
  memory from every future answer.
- **Gating** uses `RecallOptions.ValidTime = ValidTimeMode.Current` for live relevant facts.
  The Neo4j vector query and owner fallback check validity. The assembler checks expanded facts
  too, including when diagnostics are enabled. A filtered expansion can leave slots empty.
  Supersession also stamps `valid_until` as it closes a fact.
- **Firing, in its query-triggered form**, is `RecallOptions.ProspectiveFiring` (default `false`).
  On a recall it volunteers facts that *became* due since `DueLookback` (7 days) and facts whose
  `valid_until` falls inside `ExpiringWindow` (7 days), selected by **time alone** — no query
  embedding, no similarity floor, its own `MaxDueItems` budget (5) that never competes with
  `MaxFacts`, surfaced as `MemoryContext.DueFacts` / `ExpiringFacts` and rendered before every
  query-driven section. Selection by time is what makes it firing rather than gating: the item
  surfaces because its moment arrived, not because the query resembled it.

**Two things to hold onto before reading that as more than it is.** First, it is **gated twice** — the
flag *and* `ValidTime == ValidTimeMode.Current`, which is itself off by default. Setting
`ProspectiveFiring = true` alone does nothing on live recall, by design: firing reads a validity window, and a
recall ignoring valid time has no window to read. Set on `MemoryOptions.Recall`, the combination logs one warning.

Second, **the scheduler half of mechanism (3) is still deliberately absent, and that is the honest
bound on the promise.** There is no timer and no wall-clock trigger: due-item latency remains bounded
below by the user's next visit. There is exactly one hit for
`IHostedService|BackgroundService|PeriodicTimer` in `src/`, and it is a comment stating that the
background enrichment queue deliberately uses a fixed pool of worker tasks instead
([`BackgroundEnrichmentQueue.cs:19`](../src/AgentMemory.Core/Enrichment/BackgroundEnrichmentQueue.cs)).
Premature surfacing is held at zero **structurally** — the window is `(since, now]` on the valid-time
clock — with a live-graph test named for it. The as-of path deliberately does not fire, recorded in
`AsOfRecallDivergenceTests`: splicing present-tense urgency into a reconstruction of a past instant
would mislead about which world the answer describes.

**Status: BUILT, WIRED, UNMEASURED.** No retrieval-path run has scored it.

**Measurement exists for the first time.** The AgentEval 0.21.0-beta time-grounded corpus poses
`tg-asof`, `tg-current` and `tg-prospective` question families, and a perfect-context oracle answers
all three **4/4**
([`time-grounded-oracle-20260814T222455Z.json`](../artifacts/evaluation/time-grounded-oracle-20260814T222455Z.json))
— establishing the families are reachable, with the artifact's own caveat that at 4 questions per
family one question is 25 points and no percentage there is an accuracy. The retrieval-path
measurement — does the live gate surface the right facts at the right time? — has not been run.

### 6.5 Meta-memory — SUBSTRATE ONLY

**Layer:** none named. The substrate is long-term-scoped; in the product vocabulary the pieces are
filed under "Memory Governance", which is a compliance heading for what is really calibration.

Everything needed to *build* meta-memory exists, and the first pieces of the reporting layer now do
too — opt-in section diagnostics and miss counters. What still does not exist is calibration that
changes behaviour at a threshold ([§4.5](#45-meta-memory)).

**What is present:**

- `Fact.Confidence`; a six-level ordered `MemoryTrustLevel`
  (`Untrusted < UserProvided < ModelGenerated < ToolDerived < VerifiedExternal < ApplicationTrusted`).
- ACT-R-style retention scoring, computed identically in Cypher and C# ([§5.2](#52-forgetting-and-decay)).
- `access_count` / `last_accessed_at`, plus a `:MemoryReadAudit` row per recall hit
  ([`DecayQueries.cs`](../src/AgentMemory.Neo4j/Queries/DecayQueries.cs)).
- Lifecycle history (`IMemoryHistoryService`) with access count, read-audit count, invalidation time
  and supersession chain — for `Entity`/`Fact`/`Preference`
  ([`MemoryHistory.cs`](../src/AgentMemory.Abstractions/Domain/History/MemoryHistory.cs)).
- `MemoryContext.ResolvedQueryRelations` — the closest thing in the codebase to "did my vocabulary
  even contain this?"

**Measured (abstention):** **18/20 (90%)** on both arms, on the benchmark's 20-question abstention
subset (the internal per-memory-type failure analysis). The
shared failure shape is over-answering on a **false presupposition**: the question names something
that never happened, retrieval returns the semantically nearest rows, and a near-match renders into
the prompt identically to an exact match — one probe read sufficiency 0.92 on a question unanswerable
by construction. This is the one abstention failure where the *memory layer*, not the answer model,
could carry the fix, and it is precisely the "do I actually know this, or did I merely find something
nearby?" question [§4.5](#45-meta-memory) defines. One caveat for any capture/headroom analysis: the
answer-presence gate is meaningless on abstention questions — it matches the refusal sentence's own
tokens, 19 of 20 false-positives — so `_abs` rows must be fenced out of such denominators.

**What was missing, precisely — updated in place as items shipped:**

- **Retrieval diagnostics now reach every section, summary included.**
  `RecallOptions.IncludeDiagnostics` (default off) populates `RankedItems` for all five sections —
  messages, facts, entities, preferences and traces — on **both** recall paths, through the single
  `BuildRankedItems` join
  ([`MemoryContextAssembler.cs`](../src/AgentMemory.Core/Services/MemoryContextAssembler.cs)). The
  scores are the repositories' existing `(item, score)` tuples, recovered through the internal
  `IScoredLongTermSearch` / `IScoredTraceSearch` contracts, so no section costs a second query and the
  flag-off path is unchanged. The per-section summary this bullet once said was missing now exists:
  `MemoryContextSection<T>.Diagnostics` carries top and lowest scores, returned count, limit and
  floor. One gap remains: facts arriving from predicate expansion have no comparable score and are
  deliberately absent from `RankedItems` rather than carrying a placeholder.
- **`RecallResult` can now express thinness — opt-in.** It carries `TotalItemsRetrieved` and
  `Truncated`, and under `IncludeDiagnostics` each section's `Diagnostics` distinguishes
  never-searched (`Searched`) from genuinely-empty from filtered-away (`SearchedAndShort` exposes the
  owner post-filter shape) — the three failures an earlier revision of this bullet called "one
  indistinguishable output", the measured case in [§5.4](#54-isolation) among them. With the flag
  off, the output is as indistinguishable as ever.
- **Misses are now recorded — as counters, not nodes.** The audit node is still created inside
  `MATCH (n:{label} {id: $id})`, so `:MemoryReadAudit` rows exist **only for hits**. But
  `memory.recall.section.empty` and `memory.recall.section.short` now count, per section, every
  recall in which memory had nothing (or nearly nothing) to say — deliberately shipped as counters
  rather than stored nodes, sidestepping the unbounded-growth trap
  [§8.4](#84-meta-memory-that-reports-its-own-sufficiency) warned about. An empty recall section can
  now say why it is empty.
- **Trust is stamped per request, not per message.** `request.TrustLevel ?? _options.DefaultTrustLevel`
  is resolved once per extraction call
  ([`MemoryExtractionPipeline.cs:66`](../src/AgentMemory.Core/Services/MemoryExtractionPipeline.cs),
  `.Batch.cs:75`) and applied uniformly in `PersistenceStage`. The default is `UserProvided`. On the
  Neo4j extraction path, `ModelGenerated` is therefore unreachable — the enum has exactly the right
  member and nothing can assign it. (It *is* assigned on the NAMS recall path, where provenance is
  derived per message role: `NamsRecallService.ProvenanceForRole` — and now on traces, which default
  to `ReasoningMemoryOptions.DefaultTraceTrustLevel = ModelGenerated`.)
- **Trust is a bypass and a demotion, never an admission floor.** `MinimumTrustForAdmissionBypass`
  defaults to `ApplicationTrusted` — the maximum — so nothing bypasses injection screening;
  `MinimumTrustForSystemRole` defaults to `Untrusted` — the minimum — so nothing is demoted. Both
  defaults are deliberately inert. There is no "admit nothing below level L" gate for memory items.
- **Absence can now be reported, but still changes nothing.** `RecallOptions.LegibleForgetting`
  (default off) makes a specific negative statement — *"I knew things about this topic and let them
  go"* — with a count and dates, from a probe over facts the prune stamped `invalidated_reason =
  'decay'`. That is the negative-evidence shape [§4.5](#45-meta-memory) says is usually unrecorded, and
  it is the first of it here. It does **not** promote meta-memory past SUBSTRATE ONLY: it fires only
  when the fact section came back empty from a search that ran, it returns at most one summary, and
  nothing in the system takes a different action because of it. Calibration that crosses a decision
  boundary is still absent.
- **Decay's own inputs can now be written off the caller's thread.** `MemoryOptions.UseAccessTrackingQueue`
  (default off) moves the `access_count`/`last_accessed_at` writes onto a root-owned bounded queue that
  drops rather than blocks, and counts its drops. It changes when the substrate is written, never what
  is computed from it.

### 6.6 Agent-episodic (reasoning traces) — BUILT, WIRED, MEASURED in part

In the product vocabulary this is the **reasoning memory** layer
([§2.1](#21-the-three-layers-as-the-code-defines-them)). The graph layer is the most structurally
developed part of the system after semantic memory:

- Labels `ReasoningTrace` / `ReasoningStep` / `ToolCall` / `Tool`; edges `HAS_STEP`, `USES_TOOL`,
  `INSTANCE_OF`, `TOUCHED`, `HAS_TRACE`, `INITIATED_BY`, `TRIGGERED_BY`.
- `ReasoningTrace` carries `Task`, `TaskEmbedding`, `Outcome`, `Success (bool?)`, `OwnerId`, start and
  completion timestamps
  ([`ReasoningTrace.cs`](../src/AgentMemory.Abstractions/Domain/Reasoning/ReasoningTrace.cs)).
- Task text is auto-embedded on trace creation; recall is owner-scoped vector search over
  `task_embedding_idx` with the same over-fetch anti-starvation as facts, plus an as-of variant.
- Retrieval is budgeted (`RecallOptions.MaxTraces = 3`), delivered as `MemoryContext.SimilarTraces`,
  and rendered by the MAF adapter.
- `RecallOptions.SuccessfulTracesOnly` exists and **is** forwarded on *both* recall paths — live
  ([`MemoryContextAssembler.cs:267`](../src/AgentMemory.Core/Services/MemoryContextAssembler.cs)) and
  as-of (line ~424). The as-of path passed a hardcoded `null` until the two were reconciled; the same
  option now means the same thing whichever path runs, and the default is still `null` (no filter) on
  both. Other `RecallOptions` members *are* still live-path-only, by construction rather than by
  decision: `Intent` (the ranking override) and `ExpandFactsByPredicate` / `MaxExpandedFacts` /
  `ResolveQueryRelations` have no effect under `AssembleContextAsOfAsync`. `IncludeDiagnostics`
  (`RankedItems`) *is* honoured on both paths, for the four sections the as-of snapshot retrieves;
  its `RelevantMessages` stays empty because that path runs no semantic message search at all.
  `MaxRelevantMessages` and the GraphRAG blend are excluded there deliberately and say so in the
  source.

**What does not work, stated plainly:**

- **There is no automatic producer.** This is the difference that makes the three layers non-peers.
  Long-term memory is filled by the extraction pipeline with no application code; reasoning memory has
  no interceptor, no middleware and no pipeline hook. The only production callers of `StartTraceAsync`
  are `AgentTraceRecorder` and the MCP `memory_start_trace` tool, both of which an application author
  must invoke by hand. `MemoryService` never starts a trace.
- **No host can read a trajectory back.** `GetTraceWithStepsAsync` has **no caller in `src/`** — only
  the CLI evaluator, the TCK bridge and tests. `IReasoningMemoryService` exposes no tool-call read
  method at all. The MCP reasoning surface is write-only (`memory_start_trace`, `memory_record_step`,
  `memory_record_tool_call`, `memory_complete_trace`); the only read is the `similarTraces` array
  inside `memory_search` / `memory_get_context`, which returns traces **without** their steps. Even
  `GetTraceWithStepsAsync` returns steps without their tool calls.
- **Traces are orphan subgraphs in production.** `CreateInitiatedByRelationshipAsync` (trace→message),
  `CreateConversationTraceRelationshipsAsync` (`HAS_TRACE`/`IN_SESSION`) and
  `CreateTriggeredByRelationshipAsync` (tool-call→message) are all implemented and called by nothing
  outside the CLI evaluator and tests, as is `RecordTouchedEntitiesAsync` (`:TOUCHED`, the one edge
  that would tie reasoning to the knowledge graph). A live trace links to its conversation only by a
  `session_id` string property: you cannot traverse from a `:Conversation` to its reasoning.
- **Outcome capture was broken and is now fixed on the adapter — with a legacy path that still writes
  null.** `AgentTraceRecorder.CompleteTraceAsync` now has a `success` overload
  ([`AgentTraceRecorder.cs`](../src/AgentMemory.AgentFramework/AgentTraceRecorder.cs)), added as an
  overload rather than an optional parameter because the surface is locked under SemVer. The original
  three-argument form is retained for source compatibility and forwards `success: null`, so any host
  that has not migrated still stores unlabeled traces. Two consequences used to follow for those
  traces; one is fixed and one is still live. Fixed: `find_similar_tasks` now renders **three**
  states, with null meaning *unrecorded* rather than failed
  ([`MemoryQueryFacade.cs`](../src/AgentMemory.Core/Services/MemoryQueryFacade.cs); CHANGELOG
  [Unreleased]). Still live: `SuccessfulTracesOnly = true` excludes unlabeled traces entirely,
  because the predicate is `node.success = $successFilter` and in Cypher `null = true` is null.
- **Two smaller seams closed in the same pass.** `memory_start_trace` now accepts a `userId` — a
  trace recorded through MCP used to land in the shared bucket, invisible to its own tenant — and
  traces now carry a trust level at all: `ReasoningMemoryOptions.DefaultTraceTrustLevel`, defaulting
  to `ModelGenerated` ([§6.5](#65-meta-memory--substrate-only)).
- **Several recorded fields are unreachable from either host.** `ToolCall.DurationMs` and
  `ToolCall.Error` are not parameters of MCP `memory_record_tool_call` or of
  `AgentTraceRecorder.RecordToolCallAsync`, so `ToolCallStats.total_duration_ms` is always 0 for any
  host-recorded workload. `ReasoningTrace.Metadata` is not a parameter of either host's start-trace
  path. `ToolCall.Description` is never written to the `ToolCall` node at all — it is forwarded only to
  the `:Tool` aggregate, and `IReasoningMemoryService.RecordToolCallAsync` has no description
  parameter, so it is always null on create.
- **Step and tool-call timestamps are server-assigned.** `ReasoningQueries.AddStep` and
  `ToolCallQueries.Add` both hardcode `timestamp: datetime()`; a caller-supplied `TimestampUtc` is
  silently ignored. The domain types document this correctly.
- **`reasoning_step_embedding_idx` is provisioned and dead.** The index is created on every bootstrap,
  nothing populates step embeddings automatically, and no query reads it.
- **Traces are outside the maintenance machinery.** No access tracking, no `:MemoryReadAudit`, no
  decay, no history — `MemoryNodeKind` and `MemoryHistoryKind` both have exactly three members. A
  trace cannot be reinforced by use.
- **Deletion leaks `:ToolCall` nodes and inflates `:Tool` counters permanently.** See
  [§2.5](#25-two-defects-this-mapping-surfaced).
- **Retention evicts by age alone — with the one exemption promotion needs.** `PruneSessionTraces`
  orders by `started_at DESC` and deletes past `$keep`, driven by
  `ReasoningMemoryOptions.MaxTracesPerSession`. No confidence, no access count, no success. The
  exemption an earlier revision of this bullet demanded now exists: promoted procedures are excluded
  from the prune, NULL-safe in both directions
  ([`ReasoningQueries.cs:138-147`](../src/AgentMemory.Neo4j/Queries/ReasoningQueries.cs)) — without
  it, promotion would be silently undone by recency.
- **Off by default in the adapter, twice, and the recall is paid for anyway.**
  `AgentFrameworkOptions.PersistReasoningTraces = false` — with it off, `AgentTraceRecorder` returns
  synthetic in-memory objects and never contacts Neo4j. `ContextFormatOptions.IncludeReasoningTraces =
  false` — so a trace that *was* persisted is dropped before it reaches the model. Meanwhile the
  default recall policy returns `AutomaticRecallCategories.All`, which leaves `MaxTraces = 3` in place,
  so every MAF turn pays for a `task_embedding_idx` vector query whose result the renderer then
  discards. (`AutomaticRecallCategories.Default` deliberately excludes traces — but `Default` is not
  the default; `All` is.)
- **What is rendered defaults to a task title, not a trajectory.**
  `ContextFormatOptions.IncludeTraceOutcomes` (default `false`) now renders `task: outcome` on the
  MAF surface, with `ProcedureTrustClause` automatically appended so the untrusted-content framing
  from issue #92 no longer instructs the model to ignore the feature — before this shipped, the fix
  lived only in the benchmark harness
  ([`procedural-benefit-result.md`](performance/procedural-benefit-result.md) §3a). With the flag off,
  `MafTypeMapper` still emits `t.Task` and nothing else: no outcome, no success flag, no steps, no
  tool calls.
- **Two shipped samples report a persistence that does not happen.**
  `samples/AgentMemory.Sample.MinimalAgent/Program.cs` and
  `samples/AgentMemory.Sample.BlendedAgent/Program.cs` both record a trace and log
  `"Trace recorded successfully."` without ever setting `PersistReasoningTraces`, so nothing reaches
  Neo4j; their `catch` blocks, commented as expected when no live database is available, are
  unreachable on that path. This is a defect in shipped teaching material.
- **Measured — partially, and not by the benchmark.** The procedural harness now exercises this
  layer end to end through real recall: traces recorded, promoted, retrieved by task similarity,
  admitted into the prompt (witness `proceduresInContextPerAttempt = [0,1,2,3,3]`) and shown to
  change agent behaviour — one tool call saved on the rail task
  ([`procedural-benefit-result.md`](performance/procedural-benefit-result.md)); retrieval precision is
  separately instrumented
  ([`procedure-retrieval-precision-result.md`](performance/procedure-retrieval-precision-result.md)).
  What remains true: the LongMemEval evaluation corpus contains no reasoning traces. The corpus probe
  [`k6-trace-probe.json`](../artifacts/evaluation/k6-trace-probe.json) (2026-08-09) reports
  **traces: 0, steps: 0** against 10,382 entities and 14,621 messages, with `task_embedding_idx` and
  `reasoning_step_embedding_idx` both ONLINE — the zero is real emptiness, not index failure. The
  LongMemEval graph probe counts only `Entity`, `Fact`, `Preference` and their relationships
  ([`LongMemEvalGraphProbe.cs`](../tools/AgentMemory.LongMemEval/LongMemEvalGraphProbe.cs)). The perf
  harness seeds 8 traces but calls only `StartTraceAsync` + `CompleteTraceAsync`, so it creates **zero
  steps and zero tool calls** ([`PerfFixture.cs`](../tools/AgentMemory.Cli/Perf/PerfFixture.cs)).
  Step persistence, tool-call persistence, step retrieval, tool-call retrieval and tool stats are
  still covered by live-Neo4j integration tests and by nothing else.

---

## 7. Comparison with upstream `neo4j-labs/agent-memory`

AgentMemory is an independent .NET implementation inspired by the Python
[`neo4j-labs/agent-memory`](https://github.com/neo4j-labs/agent-memory) reference project. Two
mechanisms keep that claim honest, and both are executable rather than aspirational:

- **Static schema parity.** `agentmemory schema-parity` compares the .NET schema descriptor against an
  embedded snapshot of the upstream schema and classifies every divergence. A unit test fails the build
  when the report is not compatible. The intentional divergences are enumerated in code —
  [`SchemaParityPolicy.cs`](../src/AgentMemory.Neo4j/Schema/Parity/SchemaParityPolicy.cs).
- **Behavioural conformance.** `tools/AgentMemory.TckBridge` implements the upstream
  [`agent-memory-tck`](https://github.com/neo4j-labs/agent-memory-tck) protocol: **178/178** across
  Bronze, Silver and Gold. Details in [`neo4j-memory-ecosystem.md`](neo4j-memory-ecosystem.md).

**Vocabulary note, corrected.** An earlier version of this document said upstream organises around
three layers "rather than the six-type taxonomy used in this document," which was inaccurate by
omission: **the three-layer framing is this project's published vocabulary too** — the README, the
architecture doc and public write-ups all lead with it, and it is the public API surface. The
difference is not upstream-versus-us; it is product vocabulary versus analysis vocabulary, and
[§2](#2-two-vocabularies-three-memory-layers-six-memory-types) now maps them onto each other. The
three names *originate* upstream: `neo4j-labs/agent-memory` groups its package into `short_term.py`,
`long_term.py` and `reasoning.py`, and its README presents them as three columns whose captions
("Conversations & messages", "Entities, preferences, facts / POLE+O", "Reasoning traces & tool usage /
Similar task retrieval") are the source of the wording used in this project's own material.

Upstream maps its three layers onto cognitive terms in one page of its own documentation, calling
short-term the agent's *working memory*, long-term its *semantic memory*, and reasoning its *episodic
memory for problem-solving*. Its reasoning layer is also described as holding *procedural knowledge*;
the layer was originally named procedural and the `ProceduralMemory` alias for `ReasoningMemory`
survives. That double-labelling is worth knowing before comparing vocabularies: **the word "procedural"
upstream refers to the trace layer, not to stored reusable skills.** Neither implementation has
procedural memory in the full "stored, retrievable, *parameterised* skill" sense — but ours now has
the first two thirds: stored, retrievable, prune-exempt procedures via `TraceKind` promotion
([§6.3](#63-procedural-memory--built-wired-measured-one-discriminating-task)), not yet
parameterised.

### Type-by-type

Both projects use the same three layer names, so the layer column applies to both sides.

| Type | Layer | Upstream | Ours |
|---|---|---|---|
| Semantic | long-term | `Entity`/`Fact`/`Preference` + `RELATED_TO`; fixed relation vocabulary | Same labels; canonicalised predicate keys; facts included in assembled context |
| Episodic (messages) | short-term | `Conversation`/`Message`, extraction not gated by role | Same labels; extraction gated by `AssistantContentMode`, default `Ignore` |
| Procedural | *none* (ours: reasoning, as promoted traces) | absent as stored skills (the name is applied to traces) | promoted, retrievable, prune-exempt procedures via `TraceKind`; not parameterised |
| Prospective | *none* | absent | expression + gating, opt-in (`TemporalValidityMode.Extract`, `RecallOptions.ValidTime`); no firing |
| Meta-memory | *none named* | confidence, provenance via `:Extractor`, review status on dedup candidates | plus decay, access tracking, `:MemoryReadAudit`, `MemoryTrustLevel` |
| Reasoning traces | reasoning | first-class; similar-trace search defaults to successful-only | first-class; `SuccessfulTracesOnly` defaults to *no filter*; **no automatic producer** |

Two entity-model divergences sit **outside the parity verifier's scope**, which gates labels,
relationship types and property *names* — not dynamic label casing or type/subtype pairing. Both are
locked in on our side by passing tests, which is what makes them worth writing down.

- **Label casing.** Upstream's `graph/query_builder.py` routes every dynamic label through a
  `to_pascal_case` helper and emits `:Person`; we call `.ToUpperInvariant()` and emit `:PERSON`,
  asserted by `SchemaParityP1Tests.BuildDynamicLabels_ValidType_ReturnsUppercaseLabel`. A Cypher
  `MATCH (:Person)` written against upstream will not match our nodes. **Caveat on this one:** the
  upstream source read here is a v0.1.0 checkout, while the committed parity snapshot describes
  v0.5.0 and states upstream writes uppercase. The snapshot's own confidence note
  (internal schema-parity assessment) rates its non-DDL sections MEDIUM because
  `graph/queries.py` was summarised rather than read line by line, and the uppercase claim matches an
  upstream *docstring* rather than upstream's implementation. **This is unresolved for v0.5.0 and
  needs a v0.5.0 checkout to settle.**
- **Subtype validation.** Upstream validates against a **per-type dictionary** (`VALID_SUBTYPES`,
  keyed by parent type) and rejects a subtype that does not belong to its parent; ours is a flat
  21-name set, so an entity typed `PERSON` with subtype `CITY` receives both labels. Our set is also
  materially smaller than the POLE+O catalogue we ship in `DefaultSchemas`: of PERSON's six declared
  subtypes only `INDIVIDUAL` becomes a label. Conversely, upstream lets a *custom* type become a
  label and ours drops it (`BuildDynamicLabels_UnknownType_ReturnsEmptyList`).

### Where we deliberately diverge

Each item below is an entry in the parity policy or a documented decision in code, not an informal
claim.

1. **Multi-tenancy.** We scope reads and writes by a scalar `owner_id` (plus `owner_key`), indexed on
   `Fact`/`Entity`/`Preference`/`ReasoningTrace` and on the `RELATED_TO` edge. Upstream's schema has a
   `:User` label; our parity policy lists it under `UpstreamOnlyLabels` with the note ".NET scopes via
   the `owner_id` property". Our own limitation is separate and stated in [§5.4](#54-isolation): the
   scope is enforced as a post-filter on a global vector search, which is airtight for isolation and
   lossy for recall.
2. **A second temporal axis.** `invalidated_at`, `last_accessed_at`, `access_count`, `memory_id` and
   `read_at` are listed as `NetSupersetProperties` — .NET additions for the transaction-time clock and
   the read-audit trail. Upstream's temporal model is valid-time.
3. **Three extra relationship types.** `HAS_FACT`, `HAS_PREFERENCE`, `IN_SESSION`, allowlisted as
   `NetOnlyRelationshipTypes`.
4. **Zero .NET-only node labels.** `NetOnlyLabels` is empty, deliberately: adding a label is a
   conscious act that must be recorded in the policy before the parity test will pass.
5. **A typed failure taxonomy we do not model.** Upstream's trace carries `error_kind`; we have
   free-text `Outcome` plus `bool? Success`. `error_kind` sits in our `UpstreamOnlyProperties` list.
   This matters for any future procedural work, because "why it failed" is the only thing that makes a
   failed trace instructive.
6. **Opposite defaults on trace outcome filtering, on purpose.** Upstream treats successful-only as
   correctness and defaults to it. We default `SuccessfulTracesOnly` to `null` — no filter — and the
   reasoning is written into the option itself: nothing becomes a default here before it is measured
   ([`RecallOptions.cs:78-89`](../src/AgentMemory.Abstractions/Options/RecallOptions.cs)). The stated
   gate for reconsidering that default — fixing outcome capture first — has since been met: the
   adapter has a `success` overload, the facade renders three states, and traces carry a default
   trust level ([§6.6](#66-agent-episodic-reasoning-traces--built-wired-measured-in-part)); the trace
   surface has also now been measured, by the procedural harness rather than the benchmark. The
   default itself is unchanged.
7. **A set of interop-critical property names that must never drift.** `id`, `name`, `type`,
   `embedding`, `confidence`, `subject`/`predicate`/`object`, `valid_from`/`valid_until`,
   `task`/`task_embedding`, `thought`/`action`/`observation`, `tool_name`/`status`/`duration_ms` and
   others are pinned by the parity policy: a rename on either side is a build failure, which is exactly
   how a silent divergence gets caught.

---

## 8. What is deliberately not built, and what would trigger building it

Nothing in this section is scheduled. Each entry states what exists, what is missing, and the concrete
signal that would justify the work. Entries whose trigger has since fired — [§8.2](#82-procedural-memory-as-trace-promotion),
[§8.3](#83-prospective-memory-as-a-valid-time-gate), [§8.7](#87-query-formulation--built-fired-and-retired)
— are kept as records of what was built and what it measured, so the next reader inherits the result
rather than re-proposing the work.

### 8.1 Give the reasoning layer a producer and a read path

**Done since this entry was written:** the outcome gap. `AgentTraceRecorder.CompleteTraceAsync` now has
a `success` overload — an overload rather than an added optional parameter, because the method is
public and the API surface is locked under SemVer. The three-argument form is retained for source
compatibility and still forwards `success: null`, so hosts must migrate to get labelled traces.

**Still missing, and it is the larger half** ([§6.6](#66-agent-episodic-reasoning-traces--built-wired-measured-in-part)):

- **A producer.** No interceptor, middleware or pipeline hook starts a trace. Every trace in existence
  requires hand-written application code. This is why the corpus holds zero of them and why the layer
  is not a peer of the other two.
- **A host-side read path.** Neither MCP nor the MAF adapter can read back a trace's steps or its tool
  calls; `GetTraceWithStepsAsync` has no caller in `src/`, and no service method returns tool calls at
  all. A trajectory that can be written and not read is not yet memory.
- **The graph edges.** `INITIATED_BY`, `HAS_TRACE`/`IN_SESSION`, `TRIGGERED_BY` and `:TOUCHED` are all
  implemented and never called in production, so traces are orphan subgraphs joined to their
  conversation only by a string property.

**Cheapest first increments, in order:** stop paying for a discarded trace query on every MAF turn
(either default `IncludeReasoningTraces` on or exclude traces from the default recall categories); fix
the two samples that log a persistence they do not perform; delete `:ToolCall` nodes in
`DeleteBySession` and `PruneSessionTraces` ([§2.5](#25-two-defects-this-mapping-surfaced)).

**Trigger:** any host enabling `PersistReasoningTraces`. The sample defect and the tool-call leak are
defects, not feature requests.

### 8.2 Procedural memory as trace promotion

**This entry used to be a proposal; it is now a record.** All of it happened, and the design it
prescribed shipped exactly.

**Built:** the marker is `TraceKind` with `trace_kind_idx` — a **real filterable property**, not a
`Metadata` entry, exactly as this section demanded (metadata round-trips as a single serialised JSON
string, so a marker inside it would have been invisible to Cypher and both the recall filter and the
prune exemption would have degraded to full label scans; this remains the one place the project's
"land a speculative field in `Metadata` first" convention does not apply). Both traps that would have
made a naive implementation self-defeating were avoided:

- **Promotion without a prune exemption.** `PruneSessionTraces` evicts by age alone; a promoted
  procedure would have been deleted by recency. The exemption shipped, NULL-safe in both directions.
- **A filter that is not opt-in.** The TCK exercises `get_similar_traces`. The `proceduresOnly`
  predicate defaults to *inactive*, so the emitted Cypher for existing callers stays byte-identical.

**Retrieval-budget note, confirmed in practice:** promoted procedures arrive through
`task_embedding_idx` with its own budget (`MaxTraces = 3`) and a prior occupancy of zero. Unlike
episodic fact extraction, this added **no** claimant to the starved fact channel.

**Measured:** the trigger this entry named — a repeated multi-step task workload where same-task
second-attempt cost can be measured ([§4.3](#43-procedural-memory)) — was built rather than waited
for (`--procedural-benefit`, `--procedure-retrieval`; building the harness was part of the cost, and
was counted as such). The results are
[`procedural-benefit-result.md`](performance/procedural-benefit-result.md) and
[`procedure-retrieval-precision-result.md`](performance/procedure-retrieval-precision-result.md).

**The known limits belong in this record as much as the positive result:** only one of three tasks
discriminates (the incident task was solved cold by the control — hence the fifth validity rule, *the
convention must be arbitrary, not merely enforced*); on long chains promotion stores the exploration
rather than the solution (12 of 16 promoted calls on the archive task were decoys); and the shipped
similarity floor sits in a never-abstains dead zone whose knee is 0.92. Full detail in
[§6.3](#63-procedural-memory--built-wired-measured-one-discriminating-task).

### 8.3 Prospective memory as a valid-time gate

**Built — opt-in, oracle-validated; the retrieval-path measurement is still open.** The two clauses
this entry once listed as missing are shipped: `RecallOptions.ValidTime = ValidTimeMode.Current`
applies the `valid_from`/`valid_until` window on both live fact paths, default `Ignore`. The writer
exists too: `TemporalValidityMode.Extract` (1.4.0) populates the fields
([§5.5](#55-temporal-validity)).

**Trigger (b) — "enough date-bearing questions in an evaluation corpus" — was answered by building
one:** the AgentEval 0.21.0-beta time-grounded corpus poses `tg-asof`, `tg-current` and
`tg-prospective` question families, and a perfect-context oracle answers all three **4/4**
([`time-grounded-oracle-20260814T222455Z.json`](../artifacts/evaluation/time-grounded-oracle-20260814T222455Z.json))
— establishing the families are reachable, with the artifact's own caveat that at 4 questions per
family one question is 25 points and no percentage there is an accuracy. What has *not* run is the
retrieval-path measurement: whether the live gate surfaces the right facts at the right time on a
real recall path, rather than at the oracle.

**Firing has since split in two, and only half of it was ever the scary half.** The
*query-triggered* half shipped as `RecallOptions.ProspectiveFiring` (default off, additionally gated
on `ValidTime == Current`): on the next recall, facts that just became due and facts about to expire
are volunteered by **time alone**, on their own `MaxDueItems` budget, with no schema at all
([§6.4](#64-prospective-memory--expression-gating-and-query-triggered-firing-all-opt-in)). **The
*wall-clock* half remains explicitly out of scope**: a scheduler is a new hosting component with
delivery guarantees, idempotency and retry semantics, and it belongs to the orchestrator unless there
is a specific reason it cannot ([§4.4](#44-prospective-memory)). Due-item latency therefore stays
bounded below by the user's next visit, and that bound is the honest promise.

### 8.4 Meta-memory that reports its own sufficiency

**Exists, and is discarded:** the pre-owner-filter candidate count; vocabulary coverage
([§6.5](#65-meta-memory--substrate-only)). Per-item scores on the other four sections were in this
list and no longer are — see below.

**First increment — done, including its outstanding piece.** `RankedItems` is populated on the fact,
entity, preference and trace sections (alongside messages) under the existing `IncludeDiagnostics`
toggle, reusing the one `BuildRankedItems` join, on both the live and the as-of recall path. No
schema change, no extra query, no extra round trip; unchanged when the flag is off. The derived
per-section summary this entry once listed as still outstanding has since shipped as
`MemoryContextSection<T>.Diagnostics` — top and lowest scores, returned count, limit and floor.

**Why it ranks first on usefulness:** it is the instrument. Without it, the effect of every other
change on the measured 7-of-60 in [§5.4](#54-isolation) is unobservable.

**Second increment — done.** The candidates-seen-before-owner-filter count shipped as vector-recall
yield telemetry on all eight owner-scoped searches (`requested_topk`, `effective_topk`, `escalated`,
`returned` — CHANGELOG 1.4.0); the widened projection this entry predicted was exactly what it took.

**Formerly deferred — shipped, as counters rather than nodes.** Negative-evidence records could not
ride on `:MemoryReadAudit` (it is keyed on a matched `memory_id`; a miss has none), and a new node
label would have needed a growth story from the first commit — the read-audit precedent is the
warning: a recall writes roughly 25 audit rows, so an unindexed lookup over that label degraded
**with time rather than with data size**, a store fast on day one and slow on day ninety with an
unchanged graph. The shipped form sidesteps the retention problem this entry predicted:
`memory.recall.section.empty` and `memory.recall.section.short` are **counters**, not stored nodes,
and `MemoryContextSection<T>.Diagnostics` says per recall why a section is empty
([§6.5](#65-meta-memory--substrate-only)).

**Third increment — shipped, and it reports absence rather than confidence.**
`RecallOptions.LegibleForgetting` (default off) turns a specific miss into a specific statement: on a
fact section that came back empty **from a search that ran**, a probe over facts the prune stamped
`invalidated_reason = 'decay'` reports topic, count and dates — never the content, since rendering the
forgotten facts would undo the forgetting. Note what this does *not* do, because the distinction is
this entry's whole subject: it reports on the system's own history, not on the sufficiency of the
answer it is about to give, and nothing acts differently because of it.

**Trigger:** any product decision that depends on abstention ("say I don't know instead of guessing"),
or any attempt to measure the effect of a retrieval change.

### 8.5 Message-level provenance

**Missing:** per-message (ideally per-offset) `EXTRACTED_FROM` resolution ([§5.1](#51-provenance)).

**Why it is not cosmetic:** it gates the honest evaluation of extraction quality, and it gates any
salience signal derived from how often something was genuinely mentioned. A reinforcement signal
derived from our own retrievals instead would measure the ranker, not the world.

**Trigger:** the first time an extraction-quality metric needs to be able to fail.

### 8.6 Isolation pushed into the index

**Missing:** pre-filtered, partitioned, or per-tenant vector retrieval.

**Why it outranks ranking work:** every reranker reorders survivors. At a mean of 7 usable candidates
out of a 60-row budget, a reranker reorders seven items and reports success. This is the one
constraint in this document that is *measured* rather than argued, and it bounds the achievable gain
from every other retrieval change.

**Trigger:** it is already triggered. What is missing is a mechanism, not a justification — Neo4j's
vector index cannot pre-filter on a property, so the options are partitioning by tenant, a different
index strategy, or a hybrid candidate generator whose lexical half (which *can* filter before
`LIMIT`) compensates.

**A measured qualification (2026-08):** on the current benchmark corpus this constraint no longer
binds — realised coverage is 0.965–0.980 and the accuracy cliff sits in a coverage band the system
never enters ([§5.6](#56-retrieval-budget)). The starvation mechanism is real and returns with every
tenant added; the corpus that would show it moving accuracy is not the one we have.

### 8.7 Query formulation — built, fired, and retired

The obvious next retrieval lever — rewriting the retrieval query instead of using the question
verbatim — was built, pre-registered, run, and **retired**
(the internal query-formulation experiment). The mechanism demonstrably
fired: the rewriter was invoked 50/50 and changed the query 50/50, and the retrieved item IDs changed
on every hybrid question. Hybrid moved exactly **0.0000** on accuracy, session coverage and turn
coverage — a strong null: retrieval responded, the measured thing did not, because at 0.980 coverage
both queries find the gold and only filler reshuffles ([§5.6](#56-retrieval-budget)).

The run also documented a reusable trap: the first comparison used a control predating the instrument
fix that made structured turn coverage observable, manufacturing a fake 0.000 → 0.943 "gain" — a
treatment run must be compared against a control from the same build.

The arm ships opt-in and off (`--query-formulation verbatim`) as an instrument for a future,
unsaturated corpus. This entry exists so the next reader does not re-propose it.

---

## Checking these claims yourself

```bash
# Schema divergences from upstream, classified (no database needed)
agentmemory schema-parity

# Does a live database actually have every constraint and index?
agentmemory schema-check

# Deterministic memory-quality checks: persistence, retrieval, ranking,
# isolation, temporal history, provenance, latency
agentmemory evaluate
```

Related reading: [`architecture.md`](architecture.md) · [`schema.md`](schema.md) ·
[`performance/README.md`](performance/README.md) ·
[`neo4j-memory-ecosystem.md`](neo4j-memory-ecosystem.md) ·
[`security/threat-model.md`](security/threat-model.md)

---

*Last verified against the codebase on 2026-08-15. Line numbers drift; symbol names and file paths are
the durable references. If a claim here disagrees with the code, the code is right and this document is
a bug.*

### Coding recall diagnostics (opt-in)

**BUILT / WIRED / MEASURED:** the coding host can retain bounded, expiring owner/project/session-scoped
recall receipts and explicit feedback. Receipts contain selected IDs and measured timing/gate/budget
data; raw query, memory prose and arbitrary provider errors are excluded. Default responses/tools and
selected context remain unchanged. Feedback does not train models or correct memory. Deterministic
host/API/HTTP/MCP tests cover scope, expiry/capacity, permissions, failure/cancellation and off mode.
A bounded actual Linux host + OAuth/Neo4j/Ollama run passed 24/24 checks on synthetic stored memories,
including delivered-ID matching, wrong-session/project refusal, write permission, eviction and expiry.
It reused the prior synthetic world; no retrieval-quality improvement or new inference-model claim.
See [configuration and limits](coding-service.md#optional-recall-diagnostics-and-feedback).

### Coding evidence delivery (opt-in)

**BUILT / WIRED / MEASURED:** `recall_preview` delivers bounded metadata and scoped expiring selected-ID
handles; `recall_expand` rereads current owner/liveness and parent/source links before returning
untrusted text. Serialized JSON-body byte, item and deadline bounds apply. Off adds no service,
cache, tools or reads; existing recall and native injection are unchanged. Real Neo4j tests exercise
source provenance and refusal after forgetting. A real Linux-host + Keycloak OAuth + Neo4j + Ollama
run passed 27/27 checks for expansion, scope, bounds, eviction and expiry using existing synthetic memories.
This measures delivery mechanics, not improved coding answers, compiler verification or prompt-injection
immunity. Preview remains opt-in; comparative quality/cost evaluation is separate. See
[contract and limits](coding-service.md#optional-evidence-preview-and-expansion).

### Experimental module migration storage

BUILT: the held Neo4j module adapter explicitly plans/applies generated schema with a separate
ownership/intent ledger. Empty schema composition makes no database calls. Real Neo4j tests cover
bootstrap-only operation, repeat/roll-forward, competing claims, hash/shape refusal and crash recovery.
CLI commands are wired; explicit module writes now enforce first-write readiness; no module is activated automatically. See [module application](extensions/modules.md#explicit-module-schema-application).


Embedded module migration discovery is **BUILT** as an experimental metadata-only API in the held
Neo4j adapter. Its internal compiler has unit coverage for resource bounds, full-source hashes, exact
composite range/uniqueness shapes, owned namespaces, scoped backfills and conflicting ownership.
Compilation does not authorize execution. Authorized handwritten sources are **WIRED** into explicit
application, with **MEASURED** real Neo4j acceptance for composite/relationship schema, partial failure,
atomic backfill rollback, lost commit acknowledgements, concurrent matching applies and changed-input
refusal. Operator CLI plan/apply is **WIRED** through the same engine, with bounded metadata-only
source loading, optional byte pins and explicit store/actor selection. Runtime activation remains
unfinished; no automatic application or host capability probing is claimed.
[Contract and limits](extensions/modules.md#embedded-migration-source-discovery).


**Module proposal admission - BUILT, composed explicitly with the record store.** The held SDK validates and
freezes typed proposals without model/database calls. Unit coverage exercises ownership, exact scalar
bounds, source-ID membership, relationship shape and explicit shared-provider selection. Accepted
source IDs undergo actual owner/session membership verification in the explicit held Neo4j store; explicit framework ingestion has separate real-Neo4j acceptance below; proposal checks alone make no coding-memory quality claim. [Contract](extensions/modules.md#typed-proposals-and-pure-admission).


**Module ingestion orchestration - BUILT, explicitly composable with the held Neo4j record store.** Explicitly
bound providers run after owner resolution, in dependency order with awaited batch commits. Reports
preserve refusals/partial progress and unknown commit status on store errors. Recorded replay verifies
owner/request/metadata and reuses the write clock without provider calls. Controlled provider/store
tests cover these mechanics; separate fresh-Neo4j tests exercise transactional writes. Native framework-write acceptance covers inline/background delivery and fresh-session retrieval (below).
[Execution and limits](extensions/modules.md#ordered-ingestion-and-recorded-replay).


**Neo4j module record writes - BUILT / MEASURED in isolated integration tests.** Explicit store calls
verify actual source owner/session/role/content, migration readiness, locked key versions, copied
provenance and scoped live links. Tests cover concurrent writers, transaction rollback, shared writes,
merge chasing, ambiguous targets and refusal of inconsistent record owners or backward history clocks.
These tests establish storage behavior, not coding usefulness. Scoped reads/views, required-anchor filtering and explicitly enabled framework ingestion are implemented. Existing hosts gain no automatic
module writes. [Write contract and limits](extensions/modules.md#transactional-neo4j-module-writes).


**Runtime view restrictions - BUILT / MEASURED in isolated Neo4j tests.** Typed key, relationship-target
and reduced-limit arguments use the shared view/reader. Target predicates resolve scoped identities
before taking results, including across pages; runtime arguments cannot replace declared filters.
Unit checks cover validation, independent snapshots and refusal by older view implementations.
The shared view contributor accepts an explicit argument selector after owner resolution; null
selection skips storage and unsupported valid-time requests never invoke it.
The Neo4j cases passed for paging, merge-time boundaries and foreign/shared targets. Per-request
contributor arguments additionally have compiler contract coverage. This is not package/runtime acceptance.

**Bounded module history enumeration - BUILT / MEASURED in isolated integration tests.** Explicit history
selection lists retained versions of one key with an optional creation cutoff and fixed numeric
version ordering at equal timestamps. Views share the same selection and require a runtime key.
Default snapshots and manifest fingerprints are preserved. Parser/schema/admission/view checks pass;
Real Neo4j tests pass for equal-time numeric version ordering, invalidation, copied provenance,
owner isolation and query-time anchors.
The package's frozen-world and dynamic lifecycle acceptance remain separate work.

**Scoped module reads and shared views - BUILT / MEASURED in isolated integration tests.**
Explicit bound readers enforce owner/shared scope, direct dependency access, migration readiness,
current/system-time versions and required anchors before limiting results. Shared view evaluation
uses the same reader and returns exact records/provenance plus invariant rendered text. Unsupported
valid-time requests remain NotApplicable. Real Neo4j tests cover dependency refusal, typed filters,
ordering and history; existing hosts do not automatically use these APIs. Declared-view contributors and native adapter ingestion have isolated Neo4j acceptance; complete runtime lifecycle and effectiveness remain unverified. [Read/view contract](extensions/modules.md#scoped-module-reads-and-shared-views).


**Persisted-turn observer seam - BUILT / WIRED / MEASURED in isolated integration tests.** Derived Agent
Framework providers may opt into actual storage-returned source messages, owner/store identity and
completion time. Disabled observation creates no payload and reads no extra clock. Native invocation
failure, persistence failure, callback failure/cancellation and immutable source snapshots are covered.
Explicit module registration connects this seam to real ingestion and declared-view retrieval. Native
adapter acceptance exercises inline/background storage, versioned correction, actual source IDs,
fresh-session retrieval and foreign-owner exclusion. Unowned conversations are refused: the trusted
host must establish conversation ownership before ingestion. Deterministic proposals and embeddings
verify engineering contracts, not model quality or coding effectiveness. Runtime module leases remain
separate work. [Host setup and limits](extensions/modules.md#explicit-agent-framework-module-ingestion-and-views).

**Commitments package example - BUILT / WIRED; primary native world MEASURED.** Independent NuGet
consumers exercise two module versions on net8/net9/net10, structured-user-only proposals, SDK admission,
shared view arguments and exact loaded package bytes. The authoring checks use a ProbeReader. Separately,
the packaged v1 native world passed 148 checks on isolated Neo4j: actual stored messages/provenance,
corrections, replay, owner isolation, time-pinned history, fresh-session retrieval and module-off inputs.
Its terminal chat client and embeddings are deterministic; this proves wiring, not model effectiveness.
Twelve isolated negative forks and retained-data v1/v2 migration have executable acceptance runners;
compilation alone does not prove their service outcomes. Signed load/reload/unload remains separate.
[Example and verification](../eng/module-consumers/README.md).

**Native module read-time selection - BUILT / WIRED / MEASURED in the primary package world.**
`WithModuleReadTime` carries host-selected transaction/valid times through the Agent Framework session
into module compilation. Contract tests cover actual provider invocation, identity preservation,
clearing, serialization and malformed-state refusal. This does not time-pin core recall, backdate writes,
or prove model effectiveness. [Contract](extensions/modules.md#native-session-read-times).


**Experimental module ingestion telemetry - BUILT / WIRED; listener-unit verification.** Explicit
module ingestion and replay emit module/provider-bound activities on the shared AgentMemory source,
with known outcome counts, cancellation and nested store activity. Unit checks cover identity freezing,
privacy, replay, partial/uncertain outcomes and disabled paths/sampling. This is instrumentation proof,
not a memory-effectiveness result. The packaged native harness also verifies actual storage/replay trace nesting and privacy with isolated Neo4j. Signed runtime lifecycle tracing remains separate. [Contract](extensions/modules.md#module-ingestion-telemetry).

**Experimental module compiler telemetry - BUILT / WIRED through explicit host binding; listener-unit verification.**
The resolution-first constructor and DI overload freeze module/contributor identity and emit nested
compile/contribute activities with omission reasons and known counts. Legacy DI, exclusions, core-only
paths and no-data sampling retain their behavior. Tests cover scoped DI, rejected bindings, cancellation,
privacy and identity mutation. The packaged native harness verifies actual host/database nesting, core-only controls and read-free negative cases; this is not model-effectiveness evidence. [Contract](extensions/modules.md#module-compiler-telemetry).

**Experimental module migration telemetry - BUILT / WIRED; controlled transaction tests.**
Explicit plan/apply and owned migration steps emit shared-source activities with an attempted-definition
count on each owned step, including failed attempts. Set-level bookkeeping is
not attributed to an arbitrary module. Known refusal, failure, cancellation, empty composition and
repeat no-op outcomes are tested; assessment counts do not claim newly modified records. A real-Neo4j
integration check passed, as did native package trace acceptance across primary, negative and retained-data upgrade scenarios. Repeat Apply is observed as read-only.
[Contract](extensions/modules.md#module-migration-telemetry).


**Two-stage adapter admission - BUILT; adapter-seam unit verification.** Derived Agent Framework
adapters can admit untrusted items once, select them, and render with the existing escaping/wrapper.
Cross-provider/category reuse is refused. Tests cover strict/default and stateful custom policies,
repeat measurement without policy calls, and unchanged direct-rendering output. The explicit native
selection registration below consumes this seam; the seam itself does not activate judging or budgets.
[Contract](extensions/modules.md#admission-before-module-selection).


**Bound module candidate projection - BUILT; deterministic contract tests.** The compiler stamps
metadata identity and rejects relabeled contributions. Views carry typed stored-version/source
references; an explicitly called projector copies a bounded prefix into stable keyed candidates.
Tests cover unrelated modules, version changes, mutable source lists, ordinal-only items and
unselected-tail access. The selector/native registration below adds duplicate handling, optional judging
and shared output budgets; safe deadlines remain unfinished. [Contract](extensions/modules.md#bound-module-candidates-and-provenance).


**Explicit SDK module selection - BUILT; deterministic contract tests.** The caller supplies host
admission/rendering and can explicitly enable an existing IMemoryGate. Duplicate records retain
all origins; conflicts are omitted. Complete finite scores, final negative decisions, bounded
outage fallback, whole-item UTF-8 limits and stage receipts are covered. Unicode boundaries and
zero output budgets are exercised. Explicit native wiring is available below; safe deadlines/draining and real-service
selection acceptance remain unfinished; no relevance-quality improvement is claimed.
[Contract](extensions/modules.md#explicit-module-selection).


**Native module selection - BUILT / WIRED; deterministic adapter tests.** Explicit registration
connects the SDK selector to the provider's actual admission and rendering. Configured-gate opt-in,
stateful policy evaluation once, provenance, exact output budgets, core preservation and owner/store
scope are exercised through native DI. Scoped observers expose results without a global last-result
slot. Empty/off paths avoid extra selection calls. Real isolated Neo4j selection acceptance and safe
shared deadlines/draining remain unfinished. No model-effectiveness claim.
[Configuration](extensions/modules.md#native-module-selection-registration).

**Evidence-based identity — BUILT / WIRED for initial ingestion and explicit host evidence;
MEASURED with deterministic tests and disposable Neo4j, not real-model accuracy.** The opt-in
[identity-evidence extension](extensions/identity-evidence.md) provides bounded candidates,
atomic decisions, original observations, pending proposals and decision-owned Fact-role support.
Fuzzy/vector scores only select candidates. Supported calendar values and explicitly verified
host identifiers drive deterministic identity; uncertainty preserves separate observations.

The optional host provider receives frozen scoped inputs before candidate reads. Its supplied
keys/kind/name namespace retain authority and source independently of model attributes. Eligible
assertions for new/pending original observations are indexed atomically with decision/facts;
confirmed targets are not upserted and replay does not reassert them. Original Fact words survive.
Disabled remains default and does not resolve/call those services, issue identity queries or
change prompts.

Temporal integrity is **BUILT / WIRED / VERIFIED for the supported finite grammar**, including
calendar ranges and surrounding-whitespace cases. It protects stored literals and admissible ABOUT
links without inventing years or repairing historical data. Scoped owner erasure and reserved-owner
migration have their own verified increments. These are not complete review/revoke/export/import.

The latest accepted host/index checkpoint passes 7,899 full-root cases, 511 focused cases on each
.NET 8/9/10 and 230 real-store consumer cases, zero skips. The subsequent dedicated-model
registration has 521 focused passes per runtime and 7,909 full-root passes after a guarded retry;
the earlier resource-aborted/incomplete attempts remain recorded. See [exact implementation status](evidence-based-identity-implementation.md) for snapshots
and failed/incomplete attempts; these figures must not be added as independent coverage.

The contextual adapter and explicit dedicated-client registration are built. Core invocation
and one shared call budget per ingestion now pass ten actual ingestion/DI cases after missing-wiring
failures. Typed receipts and fresh source/candidate confirmation/replay now pass the current
7,935 root, 547-per-runtime and 249-consumer live checkpoint after four reproduced review failures.
Review/revocation, RELATED_TO endpoint ownership, event-to-place/presence expansion and real-model/final
delivery acceptance remain unfinished. Model registration alone does not enable identity.
The core ingestion owns its transaction; no model runs inside it. Writer-named closings remain
a separate post-commit best-effort consequence, so their failure can leave older Facts live.


### Identity review qualification checkpoint

**BUILT / narrowly WIRED:** the opt-in Neo4j decision repository supports explicit confirm,
reject and revoke, immutable revision history, expected-version checks and idempotent
operation retry. Four initial real-store lifecycle tests pass, including retained originals,
unrelated support preservation and owner isolation. Fifteen review contract/payload controls
pass on net10. These are separate from the older complete-root and focused-runtime receipts.

**Not MEASURED for answer quality:** no real-model quality run has evaluated this increment.
Broader concurrency/fault/subsequent-write checks, native ownership export/import, event to
undated place/presence expansion and full current acceptance remain open. These four tests
do not close the identity goal or establish perfect identity precision.


### Event details through decision-owned support

`RecallOptions.EventDetails` is a live recall capability that follows identity (null by default). After date-window,
upcoming and overlap selection, it takes at most10 dated seed facts and follows their current
`HAS_IDENTITY_BINDING` / `DECIDED_BY` / `RESOLVES_TO` support to live `EVENT` entities. One scoped
read considers at most20 event identities and returns at most `MaxEventDetailFacts` additional facts
(default8, maximum64). It does not traverse `POSSIBLE_SAME_AS`, generic `ABOUT`, names, people or
locations to guess that two events are equal. Closed facts and retired events are excluded.

Details such as Córdoba or required physical presence need no date of their own. They must already
have explicit fact-role support for that event; missing extraction/binding evidence is not invented.
This increment does not expand undated relationship-only claims or infer an event from words buried
inside a sentence. The representative model cases will measure this coverage and any required fix.

`RecallOptions.PersonDetails` (ILC-33, off unless `true` while a person named only inside facts gets no identity decision) does the same for people. Every live `PERSON` entity of
the owner is read with the names it is known by (at most 1,000); a name that appears in the question as whole words,
case and accents aside, and belongs to one person only, names that person (at most 3), who is expanded when facts are
bound to them through a decided identity. Their live facts come through the same bindings, newest first, at most
`MaxPersonDetailFacts` (default 8, maximum 64). A name two people share expands nothing, whether the other is confirmed,
an open proposal (never followed) or a person with no bound facts; an owner with 1,000 people or more expands nobody.
Two reads at most (PEOPLE-READ-FEWER): the people with their names, counted to the bound before any per-person work,
then, only when the question could name someone, who of those candidates is confirmed and their facts in one read. See
[the identity extension](extensions/identity-evidence.md#recall-for-people).

Extra facts enter `RelevantFacts` without invented vector scores, are de-duplicated against the date
sections, respect the latency allowance and share the existing total context budget. `MaxFacts=0`
or a zero detail cap suppresses the read. Point-in-time recall rejects the live-only option explicitly.
An unsupported backend rejects requested use instead of returning silent success. Neo4j requires
the enabled and migrated `identity-evidence` extension. No new schema shape is introduced.

The implementation compiles on .NET8/9/10 and has focused unit plus actual Neo4j qualification.
The physical-event model case proves the native hop; conservative Pending identities can omit
details. See [current evidence and limits](evidence-based-identity-implementation.md).

### Identity portability boundary

With `identity-evidence` enabled, export writes `agentmemory-export/2`, which carries the owner's identity state
(decisions, evidence, review history, fact bindings, open proposals, and the retired entities they point at) beside the
memories; import into an identity store recreates it for the new owner as a copy of its own, with every reference
rewritten and source messages replaced by markers of the importing owner, so imported proposals can be reviewed. Import trusts
nothing in the file it cannot verify: records belong to the importing owner, and an entity the file names but does not
carry must be shared here, or nothing is written. A format-1 export, or an import into a store without
identity, comes back as the current state, each mention folded into its confirmed identity. Imports never join what they
bring to what the destination holds. Owner erasure remains supported. See
[the identity extension](extensions/identity-evidence.md#identity-portability-boundary).

### Writer event-reference option

`LlmExtractionOptions.MemoryWriterEventIdentities` defaults to null: on where evidence-based identity runs, off
elsewhere (an explicit `true` or `false` wins). With the store-aware writer
enabled, it appends instructions to emit source-grounded `EVENT` observations and separate atomic
event-subject facts for the stated date, place and participation. The writer's default prompt
remains unchanged. This addresses the write/read seam: a retrieval hop cannot recover event details
if the writer never emits an event reference. It does not confirm identity, invent missing sources
or bypass the resolver's domain vetoes; model compliance still requires the bounded actual runs.

Enable this option alongside the existing identity writer configuration and `Recall.EventDetails`.
It is explicitly enabled in the synthetic `graph-identity-writer` arm and is not a new global
Recommended default. Unit controls for the unchanged default prompt and event-shaped writer output
pass in the current .NET8/9/10 matrix. The real physical-event hop passes; a remote identity remains Pending, so automatic expansion is not guaranteed.

**Writer references and operation contract (ILC-07/08).** In the same mode every operation carries a
`ref` field. An entity operation may set it to the label of a stored entity shown in that call; the
writer maps the label to the stored ID and keeps it only for an entity add whose quote it located
(`ExtractedEntity.Reference`). Evidence-based identity treats it as untrusted contextual evidence: it
must name a Pending, adjudicable candidate that no identically named candidate competes with, its
quote must be in the current turn, and the entity type's `AllowContextualConfirmation` decides
between confirmation and review. No model call is made; whatever is refused reaches the adjudicator.
The reply is schema-constrained; actions, text/ids, quotes, references, the `Name (TYPE)` entity form
and the event observation of every event-subject fact are checked; one targeted correction call is
made only when a check fails; what still fails is dropped (never coerced) and reported in
`UnifiedExtractionResult.Outcomes`. **Candidate source hydration (ILC-09):** with
`IIdentitySourceProvider` registered (Neo4j registers it), an eligible contextual decision with call
budget left also offers each candidate's own source text (at most two roots per candidate, 32
fragments, the byte budget), read in the decision owner's scope and re-validated when the decision is
written; missing or omitted sources are reported as diagnostics. **Context-rooted candidates (ILC-13):**
`EntityIdentityPolicy.ReviewContextRootedCandidates` (default false) nominates same-type entities observed in the
window's read-only context turns (`ExtractionOptions.ExtractionContextTurns`) for review, so "the cutover" said right
after "the go-live" reaches the adjudicator with both turns even when the writer names it differently. A free offline
calibration on three recorded runs rejected name-to-sentence similarity as the nomination signal: it ranked a different
event (0.55) above the right one (0.53). `IdentityResolutionOptions.ApplyConversationalPolicies()` applies the measured set
(EVENT, PERSON, ORGANIZATION confirmable by checked contextual evidence; places and things, LOCATION and OBJECT, too when
`ConfirmPlacesAndThings` is turned on, except that a place's or thing's "same" stays for review when the turn gives it
to another named person than the candidate's name does; everything else review-only), and
`IIdentityDecisionRepository.ListPendingAsync` gives hosts a bounded review queue of open proposals,
`CountPendingAsync` its size, and `IdentityMatchKey.For(decision)` one stable line of what decided a decision and
what held it back ("same by writer-reference", "possibly-same: ambiguous-name, uncertain", "new: different"),
also from a stored row's parts (`IdentityMatchKey.For(status, review, diagnostics)`). For a review,
`ListForEntityAsync(entityId, ownerId)` reads the decisions whose record names an entity, and `IdentityExplanation`
reads them: `HowResolved(id, decisions)` lists the decisions that resolve to it, oldest first, each with its match key,
and `WhySeparate(a, b, decisions)` says why two identities are apart (`proposed`, `rejected-on-review`, `different`,
`offered-not-chosen`, `never-offered`) with the decision behind it.
The integrity check (`IMemoryIntegrityService`, `agentmemory integrity`) adds the warning
`identity.likely-duplicates` (RM-311): per owner and type, the pairs of live entities that are probably one
thing (the same name once case, accents, punctuation and a leading "the" are folded; an alias that is the
other's name; a one-word name that is a word of the other's; a token-sort ratio of 90 or more), leaving out
the pairs an open proposal holds. Pairs, not verdicts.
`IMemoryDoctor` (TOOL-doctor, `agentmemory doctor`) is one read-only check of a host's memory: the database round trip,
what each leg runs at, traps in the host's own options (identity with nothing that can confirm a repeat, recall waiting
for its read note, no idle-connection check) and store health (the integrity rules, open proposals, creation times
stored as text), each finding with its fix.
