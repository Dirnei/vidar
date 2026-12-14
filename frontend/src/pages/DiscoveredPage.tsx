import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { Plus } from 'lucide-react';
import type { Application, DiscoveredDevice, PluginAction, Room, ActiveFilters, FilterSection } from '../types';
import { getApplications, getDiscoveredDevices, getRooms, configureDiscoveredDevice } from '../api/client';
import { ConfigureDeviceModal } from '../components/ConfigureDeviceModal';
import { ActionDialog } from '../components/ActionDialog';
import { CapabilityIcon } from '../components/CapabilityIcon';
import { deviceIconName } from '../components/iconMap';
import { FilterPanel, MobileFilterDrawer } from '../components/FilterPanel';
import { deviceTypeLabel } from '../utils/deviceType';

export function DiscoveredPage() {
  const [discovered, setDiscovered] = useState<DiscoveredDevice[]>([]);
  const [rooms, setRooms] = useState<Room[]>([]);
  const [loading, setLoading] = useState(true);
  const [configuring, setConfiguring] = useState<DiscoveredDevice | null>(null);
  const [applications, setApplications] = useState<Application[]>([]);
  const [search, setSearch] = useState('');
  const [filters, setFilters] = useState<ActiveFilters>({ protocol: new Set(), deviceType: new Set(), capability: new Set() });
  const [drawerOpen, setDrawerOpen] = useState(false);
  const [adding, setAdding] = useState<{ app: Application; action: PluginAction } | null>(null);
  const mounted = useRef(true);
  const refreshRun = useRef(0);

  const loadData = useCallback(async () => {
    const [devs, roomList] = await Promise.all([getDiscoveredDevices(), getRooms()]);
    setDiscovered(devs);
    setRooms(roomList);
    setLoading(false);
  }, []);

  useEffect(() => {
    loadData();
    // The add-device forms come from the manifests; the page still works without them.
    getApplications().then(setApplications).catch(() => setApplications([]));
  }, [loadData]);

  useEffect(() => {
    mounted.current = true;
    return () => { mounted.current = false; };
  }, []);

  // An integration publishes an added device asynchronously, and may first wait for something
  // outside our control (a prompt on the device itself): refresh now and for a while after, so
  // the device appears without a manual reload. A newer run replaces an older one.
  const refreshForAWhile = useCallback(() => {
    const run = ++refreshRun.current;
    void (async () => {
      for (const delay of [0, 1500, 4000, ...Array<number>(9).fill(4000)]) {
        if (delay > 0) await new Promise(r => setTimeout(r, delay));
        if (!mounted.current || refreshRun.current !== run) return;
        await loadData().catch(() => undefined);
      }
    })();
  }, [loadData]);

  // One card per `add-device` action of every enabled integration.
  const addDeviceForms = useMemo(
    () => applications
      .filter(app => app.enabled)
      .flatMap(app => (app.manifest?.actions ?? [])
        .filter(action => action.kind === 'add-device')
        .map(action => ({ app, action }))),
    [applications],
  );

  async function handleConfigure(name: string, roomId: string) {
    if (!configuring) return;
    await configureDiscoveredDevice(configuring.id, { name, roomId });
    setConfiguring(null);
    await loadData();
  }

  // Device type label for each discovered device, from its device class
  const devicesWithType = useMemo(
    () => discovered.map(d => ({ ...d, deviceType: deviceTypeLabel(d.deviceClass) })),
    [discovered],
  );

  // Search filter
  const searchFiltered = useMemo(() => {
    if (!search) return devicesWithType;
    const q = search.toLowerCase();
    return devicesWithType.filter(d => {
      const name = (d.metadata?.name ?? d.metadata?.friendly_name ?? d.nativeId).toLowerCase();
      const nid = d.nativeId.toLowerCase();
      const caps = d.capabilities.map(c => c.label).join(' ').toLowerCase();
      return name.includes(q) || nid.includes(q) || caps.includes(q) ||
        Object.values(d.metadata || {}).some(v => v.toLowerCase().includes(q));
    });
  }, [devicesWithType, search]);

  // Apply all filters
  const filtered = useMemo(() => {
    return searchFiltered.filter(d => {
      if (filters.protocol.size > 0 && !filters.protocol.has(d.communicationType)) return false;
      if (filters.deviceType.size > 0 && !filters.deviceType.has(d.deviceType)) return false;
      if (filters.capability.size > 0 && !d.capabilities.some(c => filters.capability.has(c.key))) return false;
      return true;
    });
  }, [searchFiltered, filters]);

  // Faceted filter sections: each section's counts reflect items passing ALL OTHER filters
  const filterSections = useMemo((): FilterSection[] => {
    // Items passing protocol + capability filters (for device type counts)
    const forDeviceType = searchFiltered.filter(d => {
      if (filters.protocol.size > 0 && !filters.protocol.has(d.communicationType)) return false;
      if (filters.capability.size > 0 && !d.capabilities.some(c => filters.capability.has(c.key))) return false;
      return true;
    });

    // Items passing deviceType + capability filters (for protocol counts)
    const forProtocol = searchFiltered.filter(d => {
      if (filters.deviceType.size > 0 && !filters.deviceType.has(d.deviceType)) return false;
      if (filters.capability.size > 0 && !d.capabilities.some(c => filters.capability.has(c.key))) return false;
      return true;
    });

    // Items passing protocol + deviceType filters (for capability counts)
    const forCapability = searchFiltered.filter(d => {
      if (filters.protocol.size > 0 && !filters.protocol.has(d.communicationType)) return false;
      if (filters.deviceType.size > 0 && !filters.deviceType.has(d.deviceType)) return false;
      return true;
    });

    // Protocol counts
    const protocolCounts = new Map<string, number>();
    for (const d of forProtocol) {
      protocolCounts.set(d.communicationType, (protocolCounts.get(d.communicationType) ?? 0) + 1);
    }

    // Device type counts
    const deviceTypeCounts = new Map<string, number>();
    for (const d of forDeviceType) {
      deviceTypeCounts.set(d.deviceType, (deviceTypeCounts.get(d.deviceType) ?? 0) + 1);
    }

    // Capability counts
    const capabilityCounts = new Map<string, number>();
    for (const d of forCapability) {
      for (const cap of d.capabilities) {
        capabilityCounts.set(cap.key, (capabilityCounts.get(cap.key) ?? 0) + 1);
      }
    }

    return [
      {
        key: 'protocol',
        label: 'Protocol',
        options: [...protocolCounts.entries()]
          .sort((a, b) => b[1] - a[1])
          .map(([value, count]) => ({ value, label: value, count })),
      },
      {
        key: 'deviceType',
        label: 'Device Type',
        options: [...deviceTypeCounts.entries()]
          .sort((a, b) => b[1] - a[1])
          .map(([value, count]) => ({ value, label: value, count })),
      },
      {
        key: 'capability',
        label: 'Capabilities',
        options: [...capabilityCounts.entries()]
          .sort((a, b) => b[1] - a[1])
          .map(([value, count]) => ({ value, label: value, count })),
      },
    ];
  }, [searchFiltered, filters]);

  const hasActiveFilters = Object.values(filters).some(s => s.size > 0);

  if (loading) {
    return <div className="main-inner"><div style={{ color: 'var(--text-muted)', padding: 24, fontFamily: 'var(--font-body)' }}>Loading discovered devices…</div></div>;
  }

  const filterPanelEl = (
    <FilterPanel
      sections={filterSections}
      activeFilters={filters}
      onFilterChange={setFilters}
      search={search}
      onSearchChange={setSearch}
      searchPlaceholder="Search devices..."
    />
  );

  return (
    <div className="content-with-filters">
      {filterPanelEl}
      <MobileFilterDrawer open={drawerOpen} onClose={() => setDrawerOpen(false)}>
        {filterPanelEl}
      </MobileFilterDrawer>
      <div className="main-inner">
        <div className="page-content">
          <div style={{ display: 'flex', alignItems: 'center', gap: 12, flexWrap: 'wrap', marginBottom: 8 }}>
            <div className="page-title" style={{ marginBottom: 0 }}>Setup</div>
            <button
              className="btn-secondary filter-toggle-btn"
              onClick={() => setDrawerOpen(true)}
              style={{ fontSize: 12, padding: '5px 12px' }}
            >
              Filters{hasActiveFilters ? ' *' : ''}
            </button>
          </div>

          <div style={{ fontSize: 14, color: 'var(--text-muted)', marginBottom: 24 }}>
            {discovered.length === 0
              ? 'Nothing new found'
              : filtered.length === discovered.length
                ? `${discovered.length} new device${discovered.length !== 1 ? 's' : ''} found`
                : `${filtered.length} of ${discovered.length} new devices`}
          </div>

          {/* One card per add-device action of the integrations; its inputs are asked in a dialog */}
          {addDeviceForms.length > 0 && (
            <section className="setup-section">
              <h2 className="section-heading">Add by address</h2>
              <div className="card-grid">
                {addDeviceForms.map(({ app, action }) => (
                  <div key={`${app.id}/${action.id}`} className="vcard">
                    <button type="button" className="vcard-main" onClick={() => setAdding({ app, action })}>
                      <span className="vcard-icon"><Plus aria-hidden size={24} strokeWidth={1.6} /></span>
                      <span className="vcard-text">
                        <span className="vcard-name">{app.manifest.displayName || app.name}</span>
                        <span className="vcard-caption is-muted">{action.label}</span>
                      </span>
                    </button>
                  </div>
                ))}
              </div>
            </section>
          )}

          <section className="setup-section">
            <h2 className="section-heading">Found on your network</h2>
            {filtered.length === 0 ? (
              <div className="empty-state">
                <p>{discovered.length === 0 ? 'No new devices found.' : 'No devices match your filter.'}</p>
              </div>
            ) : (
              <div className="card-grid">
                {filtered.map((d) => {
                  const name = d.metadata?.name ?? d.metadata?.friendly_name ?? d.nativeId;
                  const state = d.metadata?.state?.toUpperCase();
                  const offline = state === 'OFFLINE' || state === 'DISCONNECTED';
                  const model = [d.metadata?.vendor, d.metadata?.model].filter(Boolean).join(' ');
                  const caption = offline ? 'Offline' : [d.communicationType, model || d.deviceType].join(', ');
                  return (
                    <div key={d.id} className="vcard">
                      <button
                        type="button"
                        className="vcard-main"
                        title={`${name} (${d.nativeId})`}
                        aria-label={`Add ${name}, ${caption}`}
                        onClick={() => setConfiguring(d)}
                      >
                        <span className="vcard-icon"><CapabilityIcon capability={deviceIconName(d)} size={24} /></span>
                        <span className="vcard-text">
                          <span className="vcard-name">{name}</span>
                          <span className={`vcard-caption ${offline ? 'is-problem' : 'is-muted'}`}>{caption}</span>
                        </span>
                        <span aria-hidden className="vcard-pill">Add</span>
                      </button>
                    </div>
                  );
                })}
              </div>
            )}
          </section>

          {adding && (
            <ActionDialog
              appId={adding.app.id}
              appName={adding.app.manifest.displayName || adding.app.name}
              icon={adding.app.manifest.icon ?? ''}
              action={adding.action}
              actions={adding.app.manifest.actions ?? []}
              onClose={() => setAdding(null)}
              onChanged={refreshForAWhile}
            />
          )}

          {configuring && rooms.length > 0 && (
            <ConfigureDeviceModal
              rooms={rooms}
              defaultName={configuring.metadata?.name ?? configuring.metadata?.friendly_name}
              defaultRoomId={configuring.capabilities.some(c => c.key === 'presence') ? rooms.find(r => r.isHome)?.id : undefined}
              onConfirm={handleConfigure}
              onCancel={() => setConfiguring(null)}
            />
          )}

          {configuring && rooms.length === 0 && (
            <div className="modal-overlay" onClick={() => setConfiguring(null)}>
              <div className="modal-dialog" style={{ maxWidth: 320, textAlign: 'center' }}>
                <div className="modal-title">No Rooms Available</div>
                <div style={{ fontSize: 13, color: 'var(--text-muted)', marginBottom: 4 }}>
                  Please create a room first before configuring devices.
                </div>
                <div style={{ display: 'flex', justifyContent: 'center', marginTop: 8 }}>
                  <button className="btn-secondary" onClick={() => setConfiguring(null)}>
                    Close
                  </button>
                </div>
              </div>
            </div>
          )}
        </div>
      </div>
    </div>
  );
}
