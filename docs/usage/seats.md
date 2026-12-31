# Seats

A **seat** groups one display GPU with its displays, display audio,
controllers and USB devices. Name it for the place you sit, such as
**Living room** or **Office**.

For example, choose **Living room** for a local workstation in one profile,
a [Steam Link client](steam-link-client.md) in another and a
[Moonlight client](moonlight-client.md) in a third. Load the profile you
want. The same TV and gamepads follow your choice. The workstation keeps its
user and Sunshine identity. Each streaming client keeps its own connection
settings and pairings.

## Create a seat

1. Open **Seats** in the navigation. On a phone, open **More → Seats**.
   Choose **New seat** if you already have a seat.
2. Give it a unique name and select **Display GPU**. All outputs on that GPU
   go together. Two simultaneous display sessions need separate GPUs.
3. Select any [individual controllers](controllers.md), USB devices or
   external hubs. A hub includes supported input and audio interfaces on its
   branches. A controller selected individually takes priority over the hub
   or receiver that connects it.
4. Choose **Create seat**. Open **Profiles**, edit a workstation or streaming
   client and pick the seat under **Seat**. Save the profile, then review
   and load it.

Already have the hardware set up in a profile? Choose **Save as seat** on
that workload. Check the listed GPU and devices, enter a name and choose
**Create seat**. Xur saves the seat immediately. **Save profile** keeps the
new assignment. Existing profiles keep their custom hardware until you
choose a seat.

## Decide where unassigned input goes

Choose the primary workstation or client in each profile. The primary gets
unassigned input and built-in audio. A single display session gets them
automatically. Display audio follows its GPU and USB audio follows its device
or hub.

A named seat reserves its selected USB devices even when it is primary.
With **Custom hardware**, a primary's saved USB choices take effect when you
choose another primary. Check those choices when converting to a seat.

## Change or remove a seat

**Seats** lists the hardware, the loaded workload and every saved profile
that uses the seat. Choose **Edit** to change it for all of them. Xur checks
each profile before saving. A seat, GPU, controller or USB device can belong
to only one workload per profile. Selecting a hub in one seat and a device
under that hub in another also conflicts. Resolve the overlap in the named
profile and try again.

Saving leaves the running sessions alone. Review the next profile load to
see which sessions will restart. Renaming a seat leaves its hardware and
pairings intact. Disconnected saved devices stay selected. Reconnect them
or clear their checkboxes to release them.

To change a single profile, select **Custom hardware** or choose a different
seat in its editor and save. To delete a seat, remove it from all saved
profiles and unload any profile still using it. Open **Seats → Edit →
Delete seat** and confirm. Workstations and client pairings are kept.
