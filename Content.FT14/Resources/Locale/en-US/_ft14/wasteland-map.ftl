wasteland-map-program-name = Pip-Boy Map
action-name-open-wasteland-map = Tactical HUD
action-desc-open-wasteland-map = Open the compact tactical map display.
action-name-ghost-view-wasteland-map = Wendover Map
action-desc-ghost-view-wasteland-map = Open a map of the Wendover area.

# #Misfits Add - Followers death alert sent to all online Followers players when a player-controlled entity dies
followers-death-alert = [Followers Medical Alert] A new missing person has been detected. Investigate with caution.

# #Misfits Add - Label shown on FoTA tacmap for dead bodies instead of the character's name
followers-missing-person = Missing Person
# #Cythisiax Added - scout reports sent to commanders of factions at war
scout-report-departed = [Scout Report] {$size} {$faction} force has left their base.
scout-report-at-base = [Scout Report] {$faction} is holding inside their base.
scout-report-spotted = [Scout Report] {$size} {$faction} force spotted in {$region}.
scout-report-dug-in = [Scout Report] {$faction} force has dug in at {$region}.
scout-report-took-area = [Scout Report] {$faction} has taken control of {$region}.
# #F14 Add - territory entry warning
territory-enter-notice = You are entering {$faction} territory, proceed with caution.
# #Cythisiax Added - walking back out of it
territory-leave-notice = You have left {$faction} region.
# #Cythisiax Added - a spare banner in a region that already has one
territory-banner-already-here = This area already has a banner. This one won't claim anything.
# #Cythisiax Added - banner capture circle
territory-banner-no-area = This spot isn't part of any area. This banner won't claim anything.
territory-banner-base = This is the {$faction} base. Bases can't be taken.
territory-banner-own = Your faction already holds this area.
territory-banner-held = {$faction} holds this area. Tear their banner down first.
territory-banner-not-touching = This area has to touch ground {$faction} already holds.
territory-capture-started = Hold this ground. {$needed} {$faction} inside the circle for {$time} minutes.
territory-capture-abandoned = Nobody held this banner. It no longer claims anything.
territory-capture-bar = {$count} / {$needed} {$faction}
territory-capture-bar-paused = {$count} / {$needed} {$faction}, enemies in the circle
territory-radio-started = [Territory] A {$faction} banner is going up at {$area}. Get 3 people inside its circle.
territory-radio-captured = [Territory] {$faction} took {$area}.
territory-radio-broken = [Territory] Our banner at {$area} was broken.
territory-radio-abandoned = [Territory] Our banner at {$area} was left empty and gave up.
# #Cythisiax Added - a held banner can't be broken, another faction has to stand at it to tear it down
# #Cythisiax Changed - points at the Capture verb now
territory-banner-sturdy = This banner is held. Bring {$needed} of your faction into its circle, then right click it and pick Capture.
# #Cythisiax Added - tearing a held banner down is a verb now, with a cooldown on freshly taken ground
territory-capture-verb = Capture
territory-capture-cooldown = This area was just taken. It can be captured again in {$minutes}m {$seconds}s.
territory-capture-need-people = You need {$needed} of your faction inside the circle to capture this. You have {$count}.
# #Cythisiax Added - the act of war window before a Capture, and the admin alert when one starts
territory-capture-confirm-title = Capture this flag?
territory-capture-confirm-text = [color=red][bold]This is an act of war, and enemy combatants may fire upon sight.[/bold][/color]
territory-capture-confirm-yes = Yes
territory-capture-confirm-no = No
# #Cythisiax Added - asked before a flag gets placed
# #Cythisiax Added - flags need open ground, and base owners hear when someone takes ground next door
territory-banner-cramped = A flag needs {$tiles} open tiles on every side of it. Find a more open spot.
territory-build-near-banner = You can't build something solid within {$tiles} tiles of a flag.
territory-radio-bordered = [Territory] {$faction} has bordered your territory at {$area}. Defend or assault.
territory-place-confirm-title = Place this flag?
territory-place-confirm-text = [bold]Placing this flag does not automatically authorize Kill-on-Sight (KOS). KOS will only be permitted if another faction actively attempts to capture your territory flag.[/bold]
territory-capture-too-far = You walked too far from the flag.
territory-capture-admin-alert = ({$character}) of {$faction} has triggered a flag capture against {$owner} at {$area}.
territory-free-started = Hold this ground. {$needed} {$faction} inside the circle for {$minutes} minutes tears this banner down.
territory-radio-free-alert = [Territory] {$faction} is tearing down our banner at {$area}. Get there, it falls in {$minutes} minutes.
territory-radio-free-started = [Territory] We are tearing down the {$owner} banner at {$area}. Keep {$needed} people in its circle for {$minutes} minutes.
territory-radio-free-stopped = [Territory] The attack on our banner at {$area} has stopped.
territory-radio-free-lost = [Territory] {$faction} tore down our banner at {$area}. The area is free.
territory-radio-free-done = [Territory] We tore down the {$owner} banner at {$area}. The area is free.
# #Cythisiax Added - short reasons the /raid panel shows when a faction can't be raided yet
territory-raid-same = You can't raid your own faction.
territory-raid-you-hold-nothing = Your faction can't hold ground, so it can't raid factions. You can still raid groups.
territory-raid-no-base = {$faction} has no base yet.
territory-raid-need-border = Take an area touching {$area} first, connected back to your own ground.
territory-raid-other-pressing = {$other} is already pressing {$area}. Wait for them to pull out.
territory-raid-need-people = Get {$needed} of your people standing inside {$area}. It turns grey on the map when you can raid, this can take up to a minute.
territory-resource-spawned = { $area } delivered { $count } supplies to your base.
scout-size-large = Large
scout-size-medium = Medium
scout-size-small = Small
scout-faction-ncr = NCR Army
scout-faction-rangers = NCR Ranger
scout-faction-legion = Legio Vera
scout-faction-brotherhood = 509th Brotherhood of Steel
scout-faction-enclave = Enclave
scout-faction-townsfolk = Townsfolk
scout-faction-vault = Vault
scout-faction-tribal = Tribal
scout-faction-eighties = 80s
scout-faction-khans = Great Khans
scout-map-force = {$size} {$faction} force
scout-map-dug-in = {$faction} dug in
scout-map-base = {$faction} at base
