import { useState } from 'react';
import { Clock, MapPin, CheckCircle, LogOut, History } from 'lucide-react';
import { timeClockApi, staffApi } from '../../lib/services';
import { useApi } from '../../hooks/useApi';
import { LoadingSpinner, ErrorBanner, VenueSelector } from '../../components/shared';

export function TimeClockPage() {
  const [venueId, setVenueId] = useState('');
  const { data: staff, loading, error, refresh } = useApi(
    () => staffApi.list({ venueId }),
    [venueId]
  );
  const { data: entries, refresh: refreshEntries } = useApi(
    () => venueId ? timeClockApi.listEntries({ venueId }) : Promise.resolve([]),
    [venueId]
  );

  const [selectedStaffId, setSelectedStaffId] = useState('');
  const [clockingIn, setClockingIn] = useState(false);
  const [clockingOut, setClockingOut] = useState(false);
  const [result, setResult] = useState<{ success: boolean; message: string } | null>(null);
  const [showHistory, setShowHistory] = useState(false);

  const getCoords = async () => {
    const coords = { latitude: 40.7128, longitude: -74.006 };
    if (navigator.geolocation) {
      try {
        const pos = await new Promise<GeolocationPosition>((resolve, reject) => {
          navigator.geolocation.getCurrentPosition(resolve, reject, { timeout: 5000 });
        });
        coords.latitude = pos.coords.latitude;
        coords.longitude = pos.coords.longitude;
      } catch { /* fallback */ }
    }
    return coords;
  };

  const handleClockIn = async () => {
    if (!selectedStaffId || !venueId) return;
    setClockingIn(true);
    setResult(null);
    try {
      const coords = await getCoords();
      const res = await timeClockApi.clockIn({
        staffMemberId: selectedStaffId,
        venueId,
        latitude: coords.latitude,
        longitude: coords.longitude,
      });
      setResult({
        success: true,
        message: res?.geofenceVerified
          ? 'Clocked in successfully (geofence verified)'
          : 'Clocked in (geofence not verified — may be outside 150m radius)',
      });
      setSelectedStaffId('');
      refresh();
      refreshEntries();
    } catch (err) {
      setResult({ success: false, message: err instanceof Error ? err.message : 'Clock-in failed' });
    } finally {
      setClockingIn(false);
      setTimeout(() => setResult(null), 5000);
    }
  };

  const handleClockOut = async (staffMemberId: string) => {
    setClockingOut(true);
    setResult(null);
    try {
      const coords = await getCoords();
      await timeClockApi.clockOut(staffMemberId, coords.latitude, coords.longitude);
      setResult({ success: true, message: 'Clocked out successfully' });
      refresh();
      refreshEntries();
    } catch (err) {
      setResult({ success: false, message: err instanceof Error ? err.message : 'Clock-out failed' });
    } finally {
      setClockingOut(false);
      setTimeout(() => setResult(null), 5000);
    }
  };

  if (loading) return <LoadingSpinner message="Loading..." />;
  if (error) return <ErrorBanner error={error} onRetry={refresh} />;

  const activeStaff = (staff ?? []).filter(s => s.employmentStatus === 'Active');
  const openEntries = (entries ?? []).filter(e => !e.clockOutTime);

  return (
    <div className="space-y-6">
      <div className="flex items-center gap-4">
        <label className="text-sm font-medium text-gray-700">Venue:</label>
        <VenueSelector onChange={setVenueId} />
      </div>

      {result && (
        <div className={`rounded-lg p-4 flex items-start gap-3 ${result.success ? 'bg-green-50 border border-green-200 text-green-800' : 'bg-red-50 border border-red-200 text-red-800'}`}>
          {result.success ? <CheckCircle size={18} className="mt-0.5 shrink-0" /> : <Clock size={18} className="mt-0.5 shrink-0" />}
          <p className="text-sm font-medium">{result.message}</p>
        </div>
      )}

      <div className="card p-6">
        <h3 className="text-lg font-semibold mb-4">Clock In</h3>
        <div className="grid grid-cols-1 sm:grid-cols-3 gap-4 mb-4">
          <select value={selectedStaffId} onChange={e => setSelectedStaffId(e.target.value)} className="input-field">
            <option value="">Select Staff Member...</option>
            {activeStaff.map(s => (
              <option key={s.id} value={s.id}>{s.firstName} {s.lastName}</option>
            ))}
          </select>
          <div className="flex items-center gap-2 px-3 py-2.5 bg-gray-50 rounded-lg border border-gray-200">
            <MapPin size={16} className="text-gray-400" />
            <span className="text-sm text-gray-600">Geofence: 150m radius</span>
          </div>
          <button onClick={handleClockIn} disabled={clockingIn || !selectedStaffId} className="btn-primary">
            {clockingIn ? 'Clocking in...' : 'Clock In'}
          </button>
        </div>
        <p className="text-xs text-gray-500 flex items-center gap-1.5">
          <MapPin size={12} /> Browser geolocation will be used if available. Falls back to default coordinates.
        </p>
      </div>

      {/* Open entries — who's clocked in */}
      {openEntries.length > 0 && (
        <div className="card overflow-hidden">
          <div className="p-6 border-b border-gray-100 flex items-center justify-between">
            <h3 className="text-lg font-semibold">Currently Clocked In ({openEntries.length})</h3>
          </div>
          <table className="w-full">
            <thead><tr className="border-b border-gray-200 bg-gray-50">
              <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Staff</th>
              <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Clock-In Time</th>
              <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Duration</th>
              <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Geofence</th>
              <th className="px-6 py-3"></th>
            </tr></thead>
            <tbody className="divide-y divide-gray-100">
              {openEntries.map(entry => {
                const staffMember = activeStaff.find(s => s.id === entry.staffMemberId);
                const duration = Math.round((Date.now() - new Date(entry.clockInTime).getTime()) / 60000);
                return (
                  <tr key={entry.id} className="hover:bg-gray-50">
                    <td className="px-6 py-4 font-medium">{staffMember ? `${staffMember.firstName} ${staffMember.lastName}` : entry.staffMemberId.slice(0, 8)}</td>
                    <td className="px-6 py-4 text-sm text-gray-600">{new Date(entry.clockInTime).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' })}</td>
                    <td className="px-6 py-4 text-sm text-gray-600">{duration > 60 ? `${Math.floor(duration / 60)}h ${duration % 60}m` : `${duration}m`}</td>
                    <td className="px-6 py-4"><span className={`badge ${entry.isGeofenceVerified ? 'bg-green-100 text-green-800' : 'bg-amber-100 text-amber-800'}`}>{entry.isGeofenceVerified ? 'Verified' : 'Unverified'}</span></td>
                    <td className="px-6 py-4 text-right">
                      <button onClick={() => handleClockOut(entry.staffMemberId)} disabled={clockingOut} className="btn-ghost text-xs py-1.5 text-red-600 flex items-center gap-1 ml-auto">
                        <LogOut size={12} /> {clockingOut ? '...' : 'Clock Out'}
                      </button>
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
      )}

      {/* Entry history toggle */}
      <div className="flex items-center justify-between">
        <h3 className="text-lg font-semibold flex items-center gap-2"><History size={18} /> Time Clock History</h3>
        <button onClick={() => setShowHistory(!showHistory)} className="btn-ghost text-xs py-1.5">
          {showHistory ? 'Hide' : 'Show'} History
        </button>
      </div>

      {showHistory && (entries ?? []).length > 0 && (
        <div className="card overflow-hidden">
          <table className="w-full">
            <thead><tr className="border-b border-gray-200 bg-gray-50">
              <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Staff</th>
              <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Clock-In</th>
              <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Clock-Out</th>
              <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Status</th>
              <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Geofence</th>
            </tr></thead>
            <tbody className="divide-y divide-gray-100">
              {(entries ?? []).slice(0, 50).map(entry => {
                const staffMember = activeStaff.find(s => s.id === entry.staffMemberId);
                return (
                  <tr key={entry.id} className="hover:bg-gray-50">
                    <td className="px-6 py-4 text-sm font-medium">{staffMember ? `${staffMember.firstName} ${staffMember.lastName}` : entry.staffMemberId.slice(0, 8)}</td>
                    <td className="px-6 py-4 text-sm text-gray-600">{new Date(entry.clockInTime).toLocaleString([], { month: 'short', day: 'numeric', hour: '2-digit', minute: '2-digit' })}</td>
                    <td className="px-6 py-4 text-sm text-gray-600">{entry.clockOutTime ? new Date(entry.clockOutTime).toLocaleString([], { hour: '2-digit', minute: '2-digit' }) : <span className="text-amber-600 font-medium">Open</span>}</td>
                    <td className="px-6 py-4"><span className={`badge ${entry.clockOutTime ? 'bg-gray-100 text-gray-700' : 'bg-green-100 text-green-800'}`}>{entry.clockOutTime ? 'Completed' : 'Active'}</span></td>
                    <td className="px-6 py-4"><span className={`badge ${entry.isGeofenceVerified ? 'bg-green-100 text-green-800' : 'bg-amber-100 text-amber-800'}`}>{entry.isGeofenceVerified ? 'Yes' : 'No'}</span></td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
      )}

      {/* Staff roster */}
      <div className="card overflow-hidden">
        <div className="p-6 border-b border-gray-100">
          <h3 className="text-lg font-semibold">Active Staff at Venue ({activeStaff.length})</h3>
        </div>
        <table className="w-full">
          <thead>
            <tr className="border-b border-gray-200 bg-gray-50">
              <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Staff</th>
              <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Type</th>
              <th className="text-left text-xs font-medium text-gray-500 uppercase px-6 py-3">Status</th>
              <th className="text-right text-xs font-medium text-gray-500 uppercase px-6 py-3">Action</th>
            </tr>
          </thead>
          <tbody className="divide-y divide-gray-100">
            {activeStaff.map(s => {
              const isClockedIn = openEntries.some(e => e.staffMemberId === s.id);
              return (
                <tr key={s.id} className="hover:bg-gray-50">
                  <td className="px-6 py-4">
                    <div className="flex items-center gap-3">
                      <div className="w-8 h-8 bg-brand-100 rounded-full flex items-center justify-center text-xs font-medium text-brand-700">
                        {s.firstName[0]}{s.lastName[0]}
                      </div>
                      <span className="font-medium text-gray-900">{s.firstName} {s.lastName}</span>
                    </div>
                  </td>
                  <td className="px-6 py-4 text-sm text-gray-600">{s.employmentType}</td>
                  <td className="px-6 py-4"><span className="badge bg-green-100 text-green-800">Active</span></td>
                  <td className="px-6 py-4 text-right">
                    {isClockedIn ? (
                      <button onClick={() => handleClockOut(s.id)} disabled={clockingOut} className="btn-ghost text-xs py-1.5 text-red-600 flex items-center gap-1 ml-auto">
                        <LogOut size={12} /> Clock Out
                      </button>
                    ) : (
                      <button onClick={() => { setSelectedStaffId(s.id); }} className="btn-secondary text-xs py-1.5 flex items-center gap-1 ml-auto">
                        <Clock size={12} /> Clock In
                      </button>
                    )}
                  </td>
                </tr>
              );
            })}
          </tbody>
        </table>
      </div>
    </div>
  );
}
