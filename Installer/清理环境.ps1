#
# 卸载时调用:删除 LogicVerse 在西门子 Openness 白名单里登记的条目。
# 只清注册表白名单,不动"Siemens TIA Openness"组成员身份(重装后可直接复用)。
#

$ErrorActionPreference = 'SilentlyContinue'

$removed = 0
$views = @([Microsoft.Win32.RegistryView]::Registry64, [Microsoft.Win32.RegistryView]::Registry32)

foreach ($view in $views) {
    $base = [Microsoft.Win32.RegistryKey]::OpenBaseKey(
        [Microsoft.Win32.RegistryHive]::LocalMachine, $view)
    if ($null -eq $base) { continue }

    try {
        $openness = $base.OpenSubKey('SOFTWARE\Siemens\Automation\Openness', $true)
        if ($null -eq $openness) { continue }

        foreach ($versionName in @($openness.GetSubKeyNames())) {
            $whitelist = $openness.OpenSubKey($versionName + '\Whitelist', $true)
            if ($null -eq $whitelist) { continue }

            foreach ($exeName in @($whitelist.GetSubKeyNames())) {
                # 白名单按 exe 文件名建子键,只要名字里带 LogicVerse 就是本程序
                if ($exeName -match 'LogicVerse') {
                    $whitelist.DeleteSubKeyTree($exeName, $false)
                    $removed++
                }
            }

            $whitelist.Close()
        }

        $openness.Close()
    }
    catch {
        # 单个版本清理失败不影响其余版本,也不阻塞卸载
    }
    finally {
        $base.Close()
    }
}

Write-Host ('已清理 Openness 白名单条目: ' + $removed)
exit 0
