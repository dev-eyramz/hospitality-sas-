import { useCallback, useEffect, useState } from 'react';
import { BedDouble, CalendarCheck, ClipboardCheck, Plus, RefreshCw } from 'lucide-react';
import {
  hotelPmsApi,
  type HotelGuestDto,
  type HotelReservationDto,
  type HotelRoomAvailabilityDto,
  type HotelRoomDto,
  type HotelRoomTypeDto,
  type HousekeepingTaskDto,
} from '../../lib/services';
import { EmptyState, LoadingSpinner, VenueSelector } from '../../components/shared';

type HotelTab = 'reservations' | 'rooms' | 'housekeeping';

function localDate(value = new Date()) {
  const year = value.getFullYear();
  const month = String(value.getMonth() + 1).padStart(2, '0');
  const day = String(value.getDate()).padStart(2, '0');
  return `${year}-${month}-${day}`;
}

function dateOffset(days: number) {
  const value = new Date();
  value.setDate(value.getDate() + days);
  return localDate(value);
}

function newIdempotencyKey() {
  return crypto.randomUUID();
}

const tabs: { id: HotelTab; label: string; icon: typeof BedDouble }[] = [
  { id: 'reservations', label: 'Reservations', icon: CalendarCheck },
  { id: 'rooms', label: 'Rooms', icon: BedDouble },
  { id: 'housekeeping', label: 'Housekeeping', icon: ClipboardCheck },
];

export function HotelPmsPage() {
  const [venueId, setVenueId] = useState('');
  const [tab, setTab] = useState<HotelTab>('reservations');
  const [roomTypes, setRoomTypes] = useState<HotelRoomTypeDto[]>([]);
  const [rooms, setRooms] = useState<HotelRoomDto[]>([]);
  const [guests, setGuests] = useState<HotelGuestDto[]>([]);
  const [reservations, setReservations] = useState<HotelReservationDto[]>([]);
  const [tasks, setTasks] = useState<HousekeepingTaskDto[]>([]);
  const [availableRooms, setAvailableRooms] = useState<HotelRoomAvailabilityDto[]>([]);
  const [loading, setLoading] = useState(false);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);

  const [roomTypeForm, setRoomTypeForm] = useState({ name: '', baseRate: '', capacity: '2' });
  const [roomForm, setRoomForm] = useState({
    roomTypeId: '', roomNumber: '', floor: '', initialStatus: 'VacantDirty',
  });
  const [guestForm, setGuestForm] = useState({
    firstName: '', lastName: '', email: '', phone: '', nationality: '',
  });
  const [reservationForm, setReservationForm] = useState({
    guestId: '', roomTypeId: '', checkIn: localDate(), checkOut: dateOffset(1),
    adults: '1', children: '0', roomId: '',
  });
  const [taskForm, setTaskForm] = useState({ roomId: '', priority: 'Normal' });

  const load = useCallback(async () => {
    if (!venueId) return;
    setLoading(true);
    setError(null);
    try {
      const [typeRows, roomRows, guestPage, reservationPage, taskPage] = await Promise.all([
        hotelPmsApi.roomTypes(venueId),
        hotelPmsApi.rooms(venueId),
        hotelPmsApi.guests(),
        hotelPmsApi.reservations(venueId, { from: localDate() }),
        hotelPmsApi.housekeeping(venueId),
      ]);
      setRoomTypes(typeRows);
      setRooms(roomRows);
      setGuests(guestPage.items);
      setReservations(reservationPage.items);
      setTasks(taskPage.items);
      setRoomForm(current => ({
        ...current,
        roomTypeId: current.roomTypeId || typeRows[0]?.id || '',
      }));
      setReservationForm(current => ({
        ...current,
        guestId: current.guestId || guestPage.items[0]?.id || '',
        roomTypeId: current.roomTypeId || typeRows[0]?.id || '',
      }));
      setTaskForm(current => ({
        ...current,
        roomId: current.roomId || roomRows.find(room => room.status !== 'Occupied' && room.status !== 'OutOfService')?.id || '',
      }));
    } catch (caught) {
      setError(caught instanceof Error ? caught.message : 'Hotel data could not be loaded.');
    } finally {
      setLoading(false);
    }
  }, [venueId]);

  useEffect(() => { void load(); }, [load]);

  const refreshAvailability = useCallback(async () => {
    if (!venueId || !reservationForm.checkIn || !reservationForm.checkOut) return;
    try {
      const rows = await hotelPmsApi.availability({
        venueId,
        roomTypeId: reservationForm.roomTypeId || undefined,
        checkIn: reservationForm.checkIn,
        checkOut: reservationForm.checkOut,
        adults: Number(reservationForm.adults) || 1,
        children: Number(reservationForm.children) || 0,
      });
      setAvailableRooms(rows);
      setReservationForm(current => ({
        ...current,
        roomId: rows.some(room => room.roomId === current.roomId) ? current.roomId : rows[0]?.roomId || '',
      }));
    } catch (caught) {
      setAvailableRooms([]);
      setError(caught instanceof Error ? caught.message : 'Room availability could not be loaded.');
    }
  }, [venueId, reservationForm.checkIn, reservationForm.checkOut, reservationForm.roomTypeId, reservationForm.adults, reservationForm.children]);

  useEffect(() => { void refreshAvailability(); }, [refreshAvailability]);

  const runAction = async (action: () => Promise<unknown>, successMessage: string) => {
    setSaving(true);
    setError(null);
    setNotice(null);
    try {
      await action();
      setNotice(successMessage);
      await load();
      return true;
    } catch (caught) {
      setError(caught instanceof Error ? caught.message : 'The hotel operation failed.');
      return false;
    } finally {
      setSaving(false);
    }
  };

  const createRoomType = async () => {
    if (!venueId) return;
    const success = await runAction(() => hotelPmsApi.createRoomType({
      idempotencyKey: newIdempotencyKey(),
      venueId,
      name: roomTypeForm.name,
      baseRate: Number(roomTypeForm.baseRate),
      capacity: Number(roomTypeForm.capacity),
    }), 'Room type created.');
    if (success) setRoomTypeForm({ name: '', baseRate: '', capacity: '2' });
  };

  const createRoom = async () => {
    if (!venueId || !roomForm.roomTypeId) return;
    const success = await runAction(() => hotelPmsApi.createRoom({
      idempotencyKey: newIdempotencyKey(),
      venueId,
      roomTypeId: roomForm.roomTypeId,
      roomNumber: roomForm.roomNumber,
      floor: roomForm.floor || undefined,
      initialStatus: roomForm.initialStatus,
    }), 'Room created.');
    if (success) setRoomForm(current => ({ ...current, roomNumber: '', floor: '' }));
  };

  const createGuest = async () => {
    const success = await runAction(async () => {
      const created = await hotelPmsApi.createGuest({
        idempotencyKey: newIdempotencyKey(),
        firstName: guestForm.firstName,
        lastName: guestForm.lastName,
        email: guestForm.email || undefined,
        phone: guestForm.phone || undefined,
        nationality: guestForm.nationality || undefined,
      });
      setReservationForm(current => ({ ...current, guestId: created.id }));
      return created;
    }, 'Guest profile created.');
    if (success) setGuestForm({ firstName: '', lastName: '', email: '', phone: '', nationality: '' });
  };

  const createReservation = async () => {
    if (!venueId || !reservationForm.guestId || !reservationForm.roomId) return;
    const success = await runAction(() => hotelPmsApi.createReservation({
      idempotencyKey: newIdempotencyKey(),
      venueId,
      guestId: reservationForm.guestId,
      roomId: reservationForm.roomId,
      checkIn: reservationForm.checkIn,
      checkOut: reservationForm.checkOut,
      adults: Number(reservationForm.adults),
      children: Number(reservationForm.children),
    }), 'Reservation created.');
    if (success) {
      setReservationForm(current => ({ ...current, roomId: '' }));
      setAvailableRooms([]);
    }
  };

  const createHousekeepingTask = async () => {
    if (!taskForm.roomId) return;
    const success = await runAction(() => hotelPmsApi.createHousekeepingTask({
      idempotencyKey: newIdempotencyKey(),
      roomId: taskForm.roomId,
      priority: taskForm.priority,
    }), 'Housekeeping task created.');
    if (success) setTaskForm(current => ({ ...current, roomId: '' }));
  };

  const setRoomStatus = (room: Pick<HotelRoomDto, 'id' | 'roomNumber'>, status: string) =>
    void runAction(() => hotelPmsApi.changeRoomStatus(room.id, status), `Room ${room.roomNumber} updated.`);

  const changeReservation = (reservation: HotelReservationDto, action: 'checkIn' | 'checkOut' | 'cancel' | 'noShow') => {
    const actions = {
      checkIn: hotelPmsApi.checkIn,
      checkOut: hotelPmsApi.checkOut,
      cancel: hotelPmsApi.cancelReservation,
      noShow: hotelPmsApi.markNoShow,
    };
    const messages = {
      checkIn: 'Guest checked in.',
      checkOut: 'Guest checked out; a housekeeping task was opened.',
      cancel: 'Reservation cancelled.',
      noShow: 'Reservation marked as no-show.',
    };
    void runAction(() => actions[action](reservation.id), messages[action]);
  };

  const changeTask = (task: HousekeepingTaskDto, status: string) =>
    void runAction(() => hotelPmsApi.changeHousekeepingStatus(task.id, status), 'Housekeeping task updated.');

  const inputClass = 'input-field w-full';
  const tabsClass = (selected: boolean) =>
    `flex items-center gap-2 rounded-lg px-4 py-2 text-sm font-medium ${selected ? 'bg-brand-600 text-white' : 'bg-white text-gray-600 hover:bg-gray-100'}`;

  return (
    <div className="space-y-6">
      <div className="flex flex-wrap items-center justify-between gap-4">
        <div>
          <h2 className="text-2xl font-bold text-gray-900">Hotel PMS</h2>
          <p className="mt-1 text-sm text-gray-500">Manage rooms, guest stays, and housekeeping.</p>
        </div>
        <VenueSelector onChange={setVenueId} />
      </div>

      {error && <div className="rounded-lg border border-red-200 bg-red-50 p-3 text-sm text-red-700">{error}</div>}
      {notice && <div className="rounded-lg border border-green-200 bg-green-50 p-3 text-sm text-green-700">{notice}</div>}

      <div className="flex flex-wrap gap-2">
        {tabs.map(({ id, label, icon: Icon }) => (
          <button key={id} className={tabsClass(tab === id)} onClick={() => setTab(id)}>
            <Icon size={16} /> {label}
          </button>
        ))}
        <button
          className="ml-auto flex items-center gap-2 rounded-lg bg-white px-3 py-2 text-sm text-gray-600 hover:bg-gray-100"
          onClick={() => void load()}
          disabled={loading}
        >
          <RefreshCw size={15} className={loading ? 'animate-spin' : ''} /> Refresh
        </button>
      </div>

      {loading && <LoadingSpinner message="Loading hotel operations..." />}

      {!loading && tab === 'rooms' && (
        <div className="grid gap-6 xl:grid-cols-2">
          <section className="card space-y-4">
            <h3 className="font-semibold text-gray-900">Room types</h3>
            <div className="grid gap-3 sm:grid-cols-3">
              <input className={inputClass} placeholder="Type name" value={roomTypeForm.name} onChange={event => setRoomTypeForm({ ...roomTypeForm, name: event.target.value })} />
              <input className={inputClass} type="number" min="0" step="0.01" placeholder="Nightly rate" value={roomTypeForm.baseRate} onChange={event => setRoomTypeForm({ ...roomTypeForm, baseRate: event.target.value })} />
              <input className={inputClass} type="number" min="1" placeholder="Capacity" value={roomTypeForm.capacity} onChange={event => setRoomTypeForm({ ...roomTypeForm, capacity: event.target.value })} />
            </div>
            <button className="btn-primary flex items-center gap-2" onClick={() => void createRoomType()} disabled={saving || !roomTypeForm.name.trim() || roomTypeForm.baseRate === ''}>
              <Plus size={16} /> Add room type
            </button>
            <div className="divide-y divide-gray-100">
              {roomTypes.map(type => (
                <div key={type.id} className="flex justify-between py-3 text-sm">
                  <span>{type.name} · sleeps {type.capacity}</span>
                  <span className="font-medium">{type.currencyCode} {type.baseRate.toFixed(2)}</span>
                </div>
              ))}
              {roomTypes.length === 0 && <EmptyState title="No room types yet" description="Create a room type to configure capacity and nightly rate." />}
            </div>
          </section>

          <section className="card space-y-4">
            <h3 className="font-semibold text-gray-900">Rooms</h3>
            <div className="grid gap-3 sm:grid-cols-2">
              <select className={inputClass} value={roomForm.roomTypeId} onChange={event => setRoomForm({ ...roomForm, roomTypeId: event.target.value })}>
                <option value="">Select room type</option>
                {roomTypes.map(type => <option key={type.id} value={type.id}>{type.name}</option>)}
              </select>
              <input className={inputClass} placeholder="Room number" value={roomForm.roomNumber} onChange={event => setRoomForm({ ...roomForm, roomNumber: event.target.value })} />
              <input className={inputClass} placeholder="Floor (optional)" value={roomForm.floor} onChange={event => setRoomForm({ ...roomForm, floor: event.target.value })} />
              <select className={inputClass} value={roomForm.initialStatus} onChange={event => setRoomForm({ ...roomForm, initialStatus: event.target.value })}>
                <option value="VacantDirty">Vacant dirty</option>
                <option value="VacantClean">Vacant clean</option>
                <option value="OutOfService">Out of service</option>
              </select>
            </div>
            <button className="btn-primary flex items-center gap-2" onClick={() => void createRoom()} disabled={saving || !roomForm.roomTypeId || !roomForm.roomNumber.trim()}>
              <Plus size={16} /> Add room
            </button>
            <div className="overflow-x-auto">
              <table className="w-full text-left text-sm">
                <thead><tr className="border-b text-xs uppercase text-gray-500"><th className="py-2">Room</th><th>Type</th><th>Status</th><th>Set status</th></tr></thead>
                <tbody className="divide-y divide-gray-100">
                  {rooms.map(room => (
                    <tr key={room.id}>
                      <td className="py-3 font-medium">{room.roomNumber}</td><td>{room.roomTypeName}</td><td>{room.status}</td>
                      <td>
                        {room.status !== 'Occupied' && (
                          <select className="input-field py-1" value={room.status} onChange={event => setRoomStatus(room, event.target.value)}>
                            {['VacantDirty', 'VacantClean', 'OutOfService'].map(status => <option key={status} value={status}>{status}</option>)}
                          </select>
                        )}
                      </td>
                    </tr>
                  ))}
                  {rooms.length === 0 && <tr><td colSpan={4}><EmptyState title="No rooms configured" description="Add rooms for this venue." /></td></tr>}
                </tbody>
              </table>
            </div>
          </section>
        </div>
      )}

      {!loading && tab === 'reservations' && (
        <div className="space-y-6">
          <section className="card space-y-4">
            <h3 className="font-semibold text-gray-900">Book a room</h3>
            <div className="grid gap-3 md:grid-cols-4">
              <select className={inputClass} value={reservationForm.guestId} onChange={event => setReservationForm({ ...reservationForm, guestId: event.target.value })}>
                <option value="">Select guest</option>
                {guests.map(guest => <option key={guest.id} value={guest.id}>{guest.firstName} {guest.lastName}</option>)}
              </select>
              <select className={inputClass} value={reservationForm.roomTypeId} onChange={event => setReservationForm({ ...reservationForm, roomTypeId: event.target.value })}>
                <option value="">Any room type</option>
                {roomTypes.map(type => <option key={type.id} value={type.id}>{type.name}</option>)}
              </select>
              <input className={inputClass} type="date" value={reservationForm.checkIn} onChange={event => setReservationForm({ ...reservationForm, checkIn: event.target.value })} />
              <input className={inputClass} type="date" value={reservationForm.checkOut} onChange={event => setReservationForm({ ...reservationForm, checkOut: event.target.value })} />
              <input className={inputClass} type="number" min="1" value={reservationForm.adults} aria-label="Adults" onChange={event => setReservationForm({ ...reservationForm, adults: event.target.value })} />
              <input className={inputClass} type="number" min="0" value={reservationForm.children} aria-label="Children" onChange={event => setReservationForm({ ...reservationForm, children: event.target.value })} />
              <select className={inputClass} value={reservationForm.roomId} onChange={event => setReservationForm({ ...reservationForm, roomId: event.target.value })}>
                <option value="">Select available room</option>
                {availableRooms.map(room => <option key={room.roomId} value={room.roomId}>
                  {room.roomNumber} · {room.roomTypeName} · {room.currencyCode} {room.nightlyRate.toFixed(2)}/night · capacity {room.capacity}
                </option>)}
              </select>
              <button className="btn-primary flex items-center justify-center gap-2" onClick={() => void createReservation()} disabled={saving || !reservationForm.guestId || !reservationForm.roomId}>
                <CalendarCheck size={16} /> Create reservation
              </button>
            </div>
            <details className="rounded-lg border border-gray-200 p-3">
              <summary className="cursor-pointer text-sm font-medium">Create a new guest profile</summary>
              <div className="mt-3 grid gap-3 md:grid-cols-5">
                <input className={inputClass} placeholder="First name" value={guestForm.firstName} onChange={event => setGuestForm({ ...guestForm, firstName: event.target.value })} />
                <input className={inputClass} placeholder="Last name" value={guestForm.lastName} onChange={event => setGuestForm({ ...guestForm, lastName: event.target.value })} />
                <input className={inputClass} type="email" placeholder="Email" value={guestForm.email} onChange={event => setGuestForm({ ...guestForm, email: event.target.value })} />
                <input className={inputClass} placeholder="Phone" value={guestForm.phone} onChange={event => setGuestForm({ ...guestForm, phone: event.target.value })} />
                <button className="btn-primary" onClick={() => void createGuest()} disabled={saving || !guestForm.firstName.trim() || !guestForm.lastName.trim()}>Add guest</button>
              </div>
            </details>
          </section>

          <section className="card">
            <h3 className="mb-4 font-semibold text-gray-900">Reservations</h3>
            <div className="overflow-x-auto">
              <table className="w-full text-left text-sm">
                <thead><tr className="border-b text-xs uppercase text-gray-500"><th className="py-2">Guest</th><th>Room</th><th>Stay</th><th>Status</th><th>Rate/night</th><th>Actions</th></tr></thead>
                <tbody className="divide-y divide-gray-100">
                  {reservations.map(reservation => (
                    <tr key={reservation.id}>
                      <td className="py-3">{reservation.guestFirstName} {reservation.guestLastName}</td>
                      <td>{reservation.roomNumber || 'Unassigned'}</td>
                      <td>{reservation.checkIn} – {reservation.checkOut}</td>
                      <td>{reservation.status}</td>
                      <td>{reservation.currencyCode} {reservation.roomRate.toFixed(2)}</td>
                      <td className="space-x-2 whitespace-nowrap">
                        {reservation.status === 'Reserved' && <>
                          <button className="text-brand-700 hover:underline" onClick={() => changeReservation(reservation, 'checkIn')} disabled={saving}>Check in</button>
                          <button className="text-red-700 hover:underline" onClick={() => changeReservation(reservation, 'cancel')} disabled={saving}>Cancel</button>
                          <button className="text-gray-600 hover:underline" onClick={() => changeReservation(reservation, 'noShow')} disabled={saving}>No-show</button>
                        </>}
                        {reservation.status === 'CheckedIn' && <button className="text-brand-700 hover:underline" onClick={() => changeReservation(reservation, 'checkOut')} disabled={saving}>Check out</button>}
                      </td>
                    </tr>
                  ))}
                  {reservations.length === 0 && <tr><td colSpan={6}><EmptyState icon={<CalendarCheck size={40} className="text-gray-300" />} title="No reservations" description="Create a guest profile and book an available room." /></td></tr>}
                </tbody>
              </table>
            </div>
          </section>
        </div>
      )}

      {!loading && tab === 'housekeeping' && (
        <section className="card space-y-4">
          <div className="flex flex-wrap items-center justify-between gap-3">
            <div>
              <h3 className="font-semibold text-gray-900">Housekeeping tasks</h3>
              <p className="mt-1 text-sm text-gray-500">Checked-out stays open a room-turn task automatically.</p>
            </div>
            <div className="flex gap-2">
              <select className="input-field" value={taskForm.roomId} onChange={event => setTaskForm({ ...taskForm, roomId: event.target.value })}>
                <option value="">Select room</option>
                {rooms.filter(room => room.status !== 'Occupied' && room.status !== 'OutOfService').map(room => <option key={room.id} value={room.id}>{room.roomNumber}</option>)}
              </select>
              <select className="input-field" value={taskForm.priority} onChange={event => setTaskForm({ ...taskForm, priority: event.target.value })}>
                {['Low', 'Normal', 'High'].map(priority => <option key={priority}>{priority}</option>)}
              </select>
              <button className="btn-primary flex items-center gap-2" onClick={() => void createHousekeepingTask()} disabled={saving || !taskForm.roomId}><Plus size={16} /> Add task</button>
            </div>
          </div>
          <div className="divide-y divide-gray-100">
            {tasks.map(task => {
              const nextStatus: Record<string, string> = {
                Pending: 'InProgress', InProgress: 'Clean', Clean: 'Inspected',
              };
              return (
                <div key={task.id} className="flex flex-wrap items-center justify-between gap-3 py-3">
                  <div>
                    <p className="font-medium text-gray-900">Room {task.roomNumber} · {task.status}</p>
                    <p className="text-xs text-gray-500">{task.priority} priority{task.dueAt ? ` · due ${new Date(task.dueAt).toLocaleString()}` : ''}</p>
                  </div>
                  {nextStatus[task.status] && (
                    <button className="btn-secondary" onClick={() => changeTask(task, nextStatus[task.status]!)} disabled={saving}>
                      Mark {nextStatus[task.status]}
                    </button>
                  )}
                  {task.status === 'OutOfService' && (
                    <button className="btn-secondary" onClick={() => setRoomStatus(
                      rooms.find(room => room.id === task.roomId) ?? { id: task.roomId, roomNumber: task.roomNumber },
                      'VacantDirty',
                    )} disabled={saving}>
                      Return to service
                    </button>
                  )}
                </div>
              );
            })}
            {tasks.length === 0 && <EmptyState icon={<ClipboardCheck size={40} className="text-gray-300" />} title="No housekeeping tasks" description="Tasks are created at checkout or can be added manually." />}
          </div>
        </section>
      )}
    </div>
  );
}
