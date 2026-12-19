# Trusted Windows PowerShell 5.1 consumer. The calling frame owner supplies
# the existing session. No device access, initialization or host construction.
param([Ugevr.OpenVrPoseHost]$Session)

$ErrorActionPreference = 'Stop'
$state = [pscustomobject]@{
    Client = $null
    Calls = 0
    Latest = $null
    Previous = $null
}
$receive = {
    param([UGEVR.Pose.PoseBorrow]$Sample)
    $ErrorActionPreference = 'Stop'
    $pose = [UGEVR.Pose.HeadPose]::new()
    if ($null -ne $state.Previous -and
        $state.Previous.TryRead([ref]$pose) -ne [UGEVR.Pose.PoseStatus]::Expired) {
        throw 'Previous borrow still readable'
    }
    if ($Sample.TryRead([ref]$pose) -ne [UGEVR.Pose.PoseStatus]::Ok) {
        throw 'Pose unavailable'
    }
    $state.Latest = $pose
    $state.Previous = $Sample # retained only to demonstrate expiry
    $state.Calls++
}.GetNewClosure()

$client = $null
$status = [OpenVrPoseRegistration]::Attach($Session, $receive, [ref]$client)
if ($status -ne [UGEVR.Pose.PoseStatus]::Ok) {
    throw "Pose registration refused ($status)"
}
$state.Client = $client
$state
