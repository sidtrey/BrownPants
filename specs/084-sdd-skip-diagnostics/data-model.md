# Data Model: Spec Kit Skip Diagnostics

## Skipped feature diagnostic

- `Path`: repository-relative feature directory, such as `specs/017-provider-neutral-storage-mode`.
- `Code`: stable reason identifier such as `MissingEvidenceFile`, `UnsupportedStatus`, or `TaskEvidenceMismatch`.
- Ordering: case-insensitive ordinal path order with ordinal tie-break, matching existing candidate ordering.
- Sampling: first `sampleLimit` diagnostics; the analysis includes the count omitted from output.

## Analysis aggregate

- `FeatureDirectoryCount`: number of discovered feature specs.
- `FeaturesSkipped`: number that could not be classified.
- `SkippedFeatures`: bounded diagnostic sample.
- `OmittedSkippedFeatureCount`: skipped count not present in the sample.

Invariant: `FeaturesSkipped == SkippedFeatures.Count + OmittedSkippedFeatureCount`.
