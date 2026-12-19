# Writes src/Query/JoinedQuery.cs: the typed join wrappers for 2 to $Max tables. All logic is in JoinCore; these
# classes only give every lambda one typed parameter per table. Run after changing the template:
#   powershell -File CL.Data/tools/New-JoinedQuery.ps1
param([int]$Max = 8)

$ErrorActionPreference = 'Stop'
$nl = "`r`n"
$sb = New-Object System.Text.StringBuilder

function Add-Line([string]$text = '') { [void]$sb.Append($text).Append($nl) }
function Get-Types([int]$n) { (1..$n | ForEach-Object { "T$_" }) -join ', ' }

Add-Line "// Written by CL.Data/tools/New-JoinedQuery.ps1: edit the script, not this file."
Add-Line "// Typed join wrappers for 2 to $Max tables; all logic is in JoinCore."
Add-Line 'using System.Linq.Expressions;'
Add-Line 'using CL.Data.Sql;'
Add-Line 'using CodeLogic.Core.Results;'
Add-Line
Add-Line 'namespace CL.Data.Query;'
Add-Line
Add-Line '/// <summary>The projected results of a joined query.</summary>'
Add-Line '/// <typeparam name="TResult">Projected type.</typeparam>'
Add-Line 'public sealed class JoinProjection<TResult>'
Add-Line '{'
Add-Line '    private readonly JoinCore _core;'
Add-Line '    private readonly LambdaExpression _selector;'
Add-Line
Add-Line '    internal JoinProjection(JoinCore core, LambdaExpression selector)'
Add-Line '    {'
Add-Line '        _core = core;'
Add-Line '        _selector = selector;'
Add-Line '    }'
Add-Line
Add-Line '    /// <summary>Runs the query and returns every result.</summary>'
Add-Line '    public ValueTask<Result<List<TResult>>> ToListAsync(CancellationToken ct = default) => _core.SelectAsync<TResult>(_selector, ct);'
Add-Line
Add-Line '    /// <summary>The first result, or default.</summary>'
Add-Line '    public async ValueTask<Result<TResult?>> FirstOrDefaultAsync(CancellationToken ct = default)'
Add-Line '    {'
Add-Line '        var rows = await _core.Take(_core.State.Take == 0 ? 0 : 1).SelectAsync<TResult>(_selector, ct).ConfigureAwait(false);'
Add-Line '        return rows.IsSuccess ? Result<TResult?>.Success(rows.Value!.Count > 0 ? rows.Value[0] : default) : rows.Error!;'
Add-Line '    }'
Add-Line '}'

for ($n = 2; $n -le $Max; $n++) {
    $types = Get-Types $n
    $self = "JoinedQuery<$types>"
    Add-Line
    Add-Line '/// <summary>'
    Add-Line "/// A query over $n joined tables. Lambdas take one parameter per table, in join order. <c>ToListAsync</c> returns a"
    Add-Line '/// tuple of entities (a LEFT JOINed entity is null when nothing matched); <c>Select</c> projects.'
    Add-Line '/// </summary>'
    Add-Line "public sealed class $self"
    Add-Line '{'
    Add-Line '    private readonly JoinCore _core;'
    Add-Line
    Add-Line "    internal JoinedQuery(JoinCore core) => _core = core;"
    if ($n -lt $Max) {
        $next = "T$($n + 1)"
        $nextTypes = Get-Types ($n + 1)
        foreach ($kind in @(@('Join', 'Inner', 'Inner-joins'), @('LeftJoin', 'Left', 'Left-joins'))) {
            Add-Line
            Add-Line "    /// <summary>$($kind[2]) <typeparamref name=`"$next`"/> on <paramref name=`"on`"/>.</summary>"
            Add-Line "    public JoinedQuery<$nextTypes> $($kind[0])<$next>(Expression<Func<$nextTypes, bool>> on)"
            Add-Line '    {'
            Add-Line "        InnerMaps.Ensure<$next>();"
            Add-Line "        return new(_core.Join(typeof($next), SqlJoinKind.$($kind[1]), on));"
            Add-Line '    }'
        }
    }
    Add-Line
    Add-Line '    /// <summary>Adds a condition over the joined tables.</summary>'
    Add-Line "    public $self Where(Expression<Func<$types, bool>> predicate) => new(_core.Where(predicate));"
    foreach ($order in @(
            @('OrderBy', 'Sorts ascending (replacing earlier sorts).', 'false, false'),
            @('OrderByDescending', 'Sorts descending (replacing earlier sorts).', 'true, false'),
            @('ThenBy', 'Adds a secondary ascending sort.', 'false, true'),
            @('ThenByDescending', 'Adds a secondary descending sort.', 'true, true'))) {
        Add-Line
        Add-Line "    /// <summary>$($order[1])</summary>"
        Add-Line "    public $self $($order[0])<TKey>(Expression<Func<$types, TKey>> key) => new(_core.Order(key, $($order[2])));"
    }
    Add-Line
    Add-Line '    /// <summary>Returns at most <paramref name="count"/> rows.</summary>'
    Add-Line "    public $self Take(int count) => new(_core.Take(count));"
    Add-Line
    Add-Line '    /// <summary>Skips <paramref name="count"/> rows.</summary>'
    Add-Line "    public $self Skip(int count) => new(_core.Skip(count));"
    Add-Line
    Add-Line '    /// <summary>Projects each joined row.</summary>'
    Add-Line "    public JoinProjection<TResult> Select<TResult>(Expression<Func<$types, TResult>> selector) => new(_core, selector);"
    $tuple = (@('T1') + (2..$n | ForEach-Object { "T$($_)?" })) -join ', '
    $build = (1..$n | ForEach-Object { if ($_ -eq 1) { 'JoinCore.Entity<T1>(r, o, 0, t)!' } else { "JoinCore.Entity<T$_>(r, o, $($_ - 1), t)" } }) -join ', '
    Add-Line
    Add-Line '    /// <summary>Runs the query and returns the joined entities of each row.</summary>'
    Add-Line "    public ValueTask<Result<List<($tuple)>>> ToListAsync(CancellationToken ct = default) =>"
    Add-Line "        _core.EntitiesAsync(static (r, o, t) => ($build), ct);"
    Add-Line
    Add-Line '    /// <summary>Number of joined rows.</summary>'
    Add-Line '    public ValueTask<Result<long>> CountAsync(CancellationToken ct = default) => _core.CountAsync(ct);'
    Add-Line '}'
}

$target = Join-Path $PSScriptRoot '..\src\Query\JoinedQuery.cs'
[System.IO.File]::WriteAllText([System.IO.Path]::GetFullPath($target), $sb.ToString(), (New-Object System.Text.UTF8Encoding($false)))
Write-Output "Wrote $target (2 to $Max tables)"
