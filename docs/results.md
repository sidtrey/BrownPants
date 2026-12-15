[BrownPants](../README.md) / [Guides](README.md)

# Measured results

## A repeatable win: tracing a delegate callback

In a frozen persistence-bug task, vanilla Codex found **1 of 2** expected managed-impact relationships in each of three runs. With BrownPants impact evidence, it found **2 of 2** each time. Recall rose from **50% to 100%**, precision stayed at **100%**, all three pairs favored the assisted run, and all six repairs passed the same independent check.

That result demonstrates a specific BrownPants strength: following a local method-group delegate to the code it calls. It applies to this fixture and recorded Codex setup; it is not a claim that BrownPants improves every task. See the [full protocol and results](comparisons/delegate-impact-comparison.md), [scored data](comparisons/delegate-impact-comparison.json), and [frozen inputs and run archive](../examples/brownfield-bug-lab/evaluation/delegate-impact/).

## The broader brownfield task: evidence helped, advantage not proven

The [Brownfield Bug Lab](../examples/brownfield-bug-lab/) is a small .NET 10 order importer with a seeded retry-row bug, generic overloads, factory/DI wiring, and analysis-only .NET Framework, MFC/C++/CLI, and NHibernate artifacts. It keeps the old integrations visible for inspection without requiring those frameworks to build.

It also demonstrates constructor impact across a generic factory and a DI registration. Run `brownpants impact examples/brownfield-bug-lab/managed --changed Workflows/OrderImportWorkflow.cs --format markdown --limit 1000` to see the factory's target-typed `new(repository)` resolved to `OrderImportWorkflow<Order>..ctor(OrderRepository<Order>)`, then traced through the registration and test caller paths. On the checked-in fixture this produces **4 direct callers, 1 transitive caller, 2 affected projects, and 1 test-path candidate**. Those counts describe the fixture's loaded source graph; they do not prove the DI container activates that factory at runtime.

BrownPants' own reports identify the legacy project and source candidates, including **21 architecture signals** with paths and lines. Its semantic impact report resolves the four managed calls around the changed batch save: single-item `Save(T)`, batch `Save(IEnumerable<T>)`, `SaveMapped<TSource>`, and the generic forwarding call from `SaveMapped` to the batch overload. The forwarding path matters because both ordinary and mapped imports can reach the affected method. MFC and NHibernate findings remain candidates; the fixture does not prove native-to-managed runtime behavior or database behavior.

The matched agent run produced the same narrow repair in both conditions, and the same independent regression check passed after each fix. On the frozen finding rubric, Spec Kit alone reached **25% recall and 71.4% precision**; Spec Kit plus BrownPants reached **30% recall and 66.7% precision**. That result **did not meet the advantage threshold**: it improved recall by five points while precision fell. The detailed report includes all scored findings, the exact task, source evidence, token counts, and limits. This negative result stays visible so the successful delegate result is not presented as universal.

Both pre-fix checks failed with “Batch import saved 1 of 2 orders.” The driver verified the frozen task hash and ran the same post-fix check in both copies; both passed. The [full protocol, scores, run details, and limits](comparisons/brownfield-bug-lab-2026-10.md) include the machine-readable [results](comparisons/brownfield-bug-lab-2026-10-results.json). This is a measured case study, not a general performance claim.

## Grouped evidence follow-up

The next matched run added deterministic `repeatedCandidateGroups` for repeated architecture/framework locations while preserving every raw finding. BrownPants grouped five sets in the fixture: C++/CLI bridge, MFC message map, and NHibernate session factory, session, and transaction. The [current head-to-head](comparisons/brownfield-evidence-grouping-2026-10.md) scored **20/20 expected findings for both Spec Kit and Spec Kit + BrownPants** (100% recall, 86.96% precision each); both agents made the same fix. This run shows **no finding-quality advantage** for BrownPants on this prompt. The assisted run used **325,087 input / 5,010 output tokens**, while baseline used **704,193 input / 7,379 output tokens**; one pair does not establish cost or time savings. The [full results](comparisons/brownfield-evidence-grouping-2026-10-results.json) include provider token details and a retained prompt-refinement pilot. Earlier v3 evidence-handoff results are preserved but superseded because their source commit and C++/CLI line could not be verified; see the [v4 report](comparisons/brownfield-evidence-grouping-2026-10.md) for provenance limits.

BrownPants complements Spec Kit: Spec Kit structures the work; BrownPants adds evidence about the existing code and links completion claims to reviewable artifacts. Neither guarantees a correct fix or replaces human review.

A SHA-256 acceptance hash is a fingerprint of the agreed pass/fail conditions. If the criteria change during a task, the fingerprint changes and asks a maintainer to review the change. It keeps the goalposts visible; it does not prove the implementation is correct.
