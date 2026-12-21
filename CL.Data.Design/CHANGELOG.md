# Changelog

## 5.0 audit round 6

- An output directory given with a trailing slash is used as given.

## 5.0 audit round 5

- A MySQL `tinyint(1)` column is scaffolded as `bool` instead of `sbyte`. That is how CL.Data stores a `bool` and how the driver reads the column.

## 5.0 audit fixes

- Scaffolding preserves quoted column names that differ only by case and emits a case-sensitive table mapping.

## 5.0 ORM and cluster recovery

- Included XML documentation for the design command and added XML comments to scaffolded entities, columns and migration classes.
- Provider-backed scaffolding and offline model snapshots for CL.Data.
