import { useMemo } from 'react';
import { Link } from 'react-router-dom';
import { useDevices } from '../data/useDevices';
import { useEnergySummary, useEnergyToday } from '../data/useEnergySummary';
import { useNow } from '../data/useNow';
import { isUnreachable, outdoorTemperature } from '../home/roomSummary';
import { CapabilityIcon } from '../components/CapabilityIcon';
import { ChargingNotices } from '../components/ChargingNotices';
import { CALENDAR_CLASS, longDate } from '../dashboard/agenda';
import { isVehicle } from '../dashboard/vehicleModel';
import { EnergyWidget } from '../dashboard/EnergyWidget';
import { SparePowerCard } from '../dashboard/SparePowerCard';
import { MainSource } from '../dashboard/MainSource';
import { CarCard } from '../dashboard/CarCard';
import { CalendarWidget } from '../dashboard/CalendarWidget';

/**
 * The dashboard answers "what is the house doing with its power, and what is coming up". It needs
 * no configuration: a widget is there when the system has what it shows, and absent otherwise.
 */
export function DashboardPage() {
  const { devices, loading: devicesLoading } = useDevices();
  const { summary, loading: summaryLoading } = useEnergySummary();
  const today = useEnergyToday(summary.available);
  const now = useNow();

  const vehicles = useMemo(
    () => devices.filter(isVehicle).sort((a, b) => a.name.localeCompare(b.name)),
    [devices],
  );
  const calendars = useMemo(
    () => devices.filter((d) => d.deviceClass === CALENDAR_CLASS).sort((a, b) => a.name.localeCompare(b.name)),
    [devices],
  );
  const outdoor = useMemo(() => outdoorTemperature(devices), [devices]);
  const energySystem = useMemo(
    () => devices.find((d) => (summary.energySystemId ? d.id === summary.energySystemId : d.deviceClass === 'energy_system')),
    [devices, summary.energySystemId],
  );

  if (devicesLoading || summaryLoading) {
    return <div className="main-inner"><div className="page-loading">Loading…</div></div>;
  }

  const hasEnergy = summary.available;
  const energyUnreachable = !!energySystem && isUnreachable(energySystem);
  const hasCars = vehicles.length > 0;
  const hasCalendar = calendars.length > 0;
  const cars = hasCars && (
    <div className="dash-cars">
      {vehicles.map((v) => <CarCard key={v.id} device={v} />)}
    </div>
  );
  // The calendar takes the side column; without one the cars do.
  const layout = hasCalendar ? 'calendar-side' : hasCars && hasEnergy ? 'cars-side' : 'one-column';

  return (
    <div className="main-inner dashboard">
      <div className="page-content">
        <header className="home-header">
          <div>
            <h1 className="page-title" style={{ marginBottom: 0 }}>Dashboard</h1>
            <div className="dash-date">{longDate(now)}</div>
          </div>
          <div className="home-header-side">
            {hasEnergy && <MainSource source={summary.mainSource} />}
            {outdoor !== null && (
              <div className="outdoor">
                <CapabilityIcon capability="weather" size={26} />
                <span className="outdoor-value">{outdoor.toFixed(1)}°</span>
                <span>outside</span>
              </div>
            )}
          </div>
        </header>

        {/* Advice is about cars: without one there is nothing to advise. */}
        {hasCars && <ChargingNotices summary={summary} devices={vehicles} />}

        {!hasEnergy && !hasCars && (
          <div className="empty-state">
            <p>
              The dashboard fills in once an energy system or a car is connected.
              Integrations are set up under <Link className="dash-link" to="/applications">Applications</Link>.
            </p>
          </div>
        )}

        {(hasEnergy || hasCars || hasCalendar) && (
          <div className={`dash-grid ${layout}`}>
            {(hasEnergy || (hasCars && layout !== 'cars-side')) && (
              <div className="dash-col dash-main">
                {hasEnergy && (
                  <EnergyWidget
                    summary={summary}
                    today={today}
                    systemName={energySystem?.name}
                    unreachable={energyUnreachable}
                    now={now}
                  />
                )}
                {hasEnergy && <SparePowerCard summary={summary} unreachable={energyUnreachable} />}
                {layout !== 'cars-side' && cars}
              </div>
            )}
            {hasCalendar && (
              <div className="dash-col dash-side">
                <CalendarWidget calendars={calendars} now={now} />
              </div>
            )}
            {layout === 'cars-side' && <div className="dash-col dash-side">{cars}</div>}
          </div>
        )}
      </div>
    </div>
  );
}
