# Run without arguments to check the committed code. No build-time generator is required.
param([switch]$Write)
$ErrorActionPreference = 'Stop'
$path = Join-Path $PSScriptRoot '../../Assets/3rd/PurrNet/Runtime/Components/NetworkAnimator/NetAnimatorAction.cs'
$raw = [IO.File]::ReadAllText($path)
$source = $raw.Replace("`r`n", "`n")
$enum = [regex]::Match($source, '(?s)    public enum NetAnimatorAction : byte\n    \{\n(?<ids>.*?)\n    \}')
$fields = [regex]::Match($source, '(?s)        internal NetAnimatorAction type;\n(?<fields>.*?)\n        // Generated dispatch\.')
$dispatch = [regex]::Match($source, '(?s)(?<=// Generated dispatch\.[^\n]{0,256}\n)        public NetAnimatorRPC\(.*?(?=\n    \}\n\}\n#endif)')
if (!$enum.Success -or !$fields.Success -or !$dispatch.Success) {
    throw 'Cannot locate the animator IDs, payload fields and dispatch methods.'
}

# Only plain, typed fields are accepted. A missing command must fail the check,
# even when somebody also deleted its field from the source of truth.
$actions = foreach ($line in $fields.Groups['fields'].Value.Split("`n")) {
    if ($line -match '^\s*(//.*)?$') { continue }
    if ($line -cnotmatch '^        (?:internal|private) (\w+) (_\w+);$') {
        throw "Unsupported payload declaration: $line"
    }
    [pscustomobject]@{ Type = $Matches[1]; Field = $Matches[2] }
}
$payloads = [regex]::Matches($source, '(?m)^    internal struct (\w+)\b') |
    ForEach-Object { $_.Groups[1].Value } | Where-Object { $_ -cne 'NetAnimatorRPC' }
if ($actions.Count -lt 1 -or $actions.Count -gt 256 -or
    ($actions.Type | Sort-Object -Unique).Count -ne $actions.Count -or
    ($actions.Field | Sort-Object -Unique).Count -ne $actions.Count -or
    (Compare-Object $payloads $actions.Type -CaseSensitive)) {
    throw 'Every animator payload must have exactly one distinct field and one byte-sized ID.'
}

$ids = for ($i = 0; $i -lt $actions.Count; $i++) { "        $($actions[$i].Type) = $i," }
$registered = $enum.Groups['ids'].Value.Split("`n")
for ($i = 0; $i -lt $registered.Count; $i++) {
    if ($registered[$i] -cne $ids[$i]) { throw "Changing existing animator wire ID $i is not supported." }
}

function Get-AnimatorCases([switch]$Serialize) {
    foreach ($action in $actions) {
        $name = $action.Type
        $field = $action.Field
        $label = "                case NetAnimatorAction.${name}:"
        $call = if ($Serialize) { "Packer<$name>.Serialize(packer, ref $field);" } else { "$field.Apply(anim);" }
        if ("$label $call break;".Length -le 120) { "$label $call break;" }
        else { "$label`n                    $call break;" }
    }
}

$constructors = foreach ($action in $actions) {
@"
        public NetAnimatorRPC($($action.Type) action) : this()
        {
            type = NetAnimatorAction.$($action.Type);
            $($action.Field) = action;
        }
"@
}
$methods = @"
$($constructors -join "`n`n")

        public void Apply(Animator anim)
        {
            switch (type)
            {
$(Get-AnimatorCases | Join-String -Separator "`n")
                default:
                    throw new System.NotImplementedException(type.ToString());
            }
        }

        public void Serialize(BitPacker packer)
        {
            Packer<NetAnimatorAction>.Serialize(packer, ref type);

            switch (type)
            {
$(Get-AnimatorCases -Serialize | Join-String -Separator "`n")
                default:
                    throw new System.NotImplementedException(type.ToString());
            }
        }
"@
$output = $source.Replace($enum.Groups['ids'].Value, ($ids -join "`n")).Replace($dispatch.Value, $methods.Replace("`r`n", "`n"))
if ($source -cne $output) {
    if (!$Write) { throw 'Stale animator dispatch. Run GenerateAnimatorDispatch.ps1 -Write and review the changes.' }
    if ($raw.Contains("`r`n")) { $output = $output.Replace("`n", "`r`n") }
    [IO.File]::WriteAllText($path, $output, [Text.UTF8Encoding]::new($false))
}
Write-Output "Verified $($actions.Count) animator commands."
