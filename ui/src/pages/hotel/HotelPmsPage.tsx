import { useCallback, useEffect, useState } from 'react';
import { BedDouble, CalendarCheck, ClipboardCheck, Plus, RefreshCw, Settings2 } from 'lucide-react';
import {
  financeApi,
  hotelPmsApi,
  type FinanceAccountDto,
  type HotelChargeCodeDto,
  type HotelChargeRuleDto,
  type HotelCorporateAccountDto,
  type HotelGuestDto,
  type HotelRatePlanDto,
  type HotelReservationDto,
  type HotelReservationGroupDto,
  type HotelRoomAvailabilityDto,
  type HotelRoomDto,
  type HotelRoomTypeDto,
  type HotelSeasonalRateDto,
  type HousekeepingTaskDto,
} from '../../lib/services';
import { EmptyState, LoadingSpinner, VenueSelector } from '../../components/shared';

type HotelTab = 'reservations' | 'rooms' | 'housekeeping' | 'setup';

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

function displayStringList(json: string) {
  try {
    const value: unknown = JSON.parse(json);
    return Array.isArray(value) && value.every(item => typeof item === 'string')
      ? value.join(', ')
      : json;
  } catch {
    return json;
  }
}

function newIdempotencyKey() {
  return crypto.randomUUID();
}

const tabs: { id: HotelTab; label: string; icon: typeof BedDouble }[] = [
  { id: 'reservations', label: 'Reservations', icon: CalendarCheck },
  { id: 'rooms', label: 'Rooms', icon: BedDouble },
  { id: 'housekeeping', label: 'Housekeeping', icon: ClipboardCheck },
  { id: 'setup', label: 'Property setup', icon: Settings2 },
];

export function HotelPmsPage() {
  const [venueId, setVenueId] = useState('');
  const [tab, setTab] = useState<HotelTab>('reservations');
  const [roomTypes, setRoomTypes] = useState<HotelRoomTypeDto[]>([]);
  const [rooms, setRooms] = useState<HotelRoomDto[]>([]);
  const [guests, setGuests] = useState<HotelGuestDto[]>([]);
  const [corporateAccounts, setCorporateAccounts] = useState<HotelCorporateAccountDto[]>([]);
  const [reservations, setReservations] = useState<HotelReservationDto[]>([]);
  const [reservationGroups, setReservationGroups] = useState<HotelReservationGroupDto[]>([]);
  const [tasks, setTasks] = useState<HousekeepingTaskDto[]>([]);
  const [ratePlans, setRatePlans] = useState<HotelRatePlanDto[]>([]);
  const [seasonalRates, setSeasonalRates] = useState<HotelSeasonalRateDto[]>([]);
  const [chargeCodes, setChargeCodes] = useState<HotelChargeCodeDto[]>([]);
  const [chargeRules, setChargeRules] = useState<HotelChargeRuleDto[]>([]);
  const [glAccounts, setGlAccounts] = useState<FinanceAccountDto[]>([]);
  const [availableRooms, setAvailableRooms] = useState<HotelRoomAvailabilityDto[]>([]);
  const [loading, setLoading] = useState(false);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [editingReservation, setEditingReservation] = useState<HotelReservationDto | null>(null);
  const [reservationEditForm, setReservationEditForm] = useState({
    checkIn: '', checkOut: '', adults: '1', children: '0', ratePlanId: '',
  });
  const [moveRoomId, setMoveRoomId] = useState('');
  const [guestSearch, setGuestSearch] = useState('');
  const [profileGuestId, setProfileGuestId] = useState('');
  const [profileForm, setProfileForm] = useState({ preferencesJson: '{}', corporateAccountId: '' });
  const [corporateAccountForm, setCorporateAccountForm] = useState({ code: '', name: '', billingEmail: '' });
  const [mergeForm, setMergeForm] = useState({ sourceGuestId: '', targetGuestId: '' });
  const [reservationGroupForm, setReservationGroupForm] = useState({ code: '', name: '', organizerGuestId: '' });

  const [roomTypeForm, setRoomTypeForm] = useState({ name: '', baseRate: '', capacity: '2', amenities: '' });
  const [roomForm, setRoomForm] = useState({
    roomTypeId: '', roomNumber: '', floor: '', initialStatus: 'VacantDirty', features: '',
  });
  const [ratePlanForm, setRatePlanForm] = useState({
    code: '', name: '', effectiveFrom: localDate(), effectiveTo: '',
    freeCancellationDays: '', cancellationFeeType: '', cancellationFeeAmount: '',
    noShowFeeType: '', noShowFeeAmount: '',
    depositCalculationType: 'Fixed', depositAmount: '',
    depositCollectionTiming: 'AtBooking', depositDueDaysBeforeCheckIn: '3',
  });
  const [seasonalRateForm, setSeasonalRateForm] = useState({
    ratePlanId: '', roomTypeId: '', effectiveFrom: localDate(), effectiveTo: dateOffset(30),
    nightlyRate: '', minimumNights: '1',
  });
  const [chargeCodeForm, setChargeCodeForm] = useState({
    glAccountId: '', code: '', name: '', category: 'RoomRevenue',
    isTaxable: false, requiresApprovalForAdjustment: true,
  });
  const [chargeRuleForm, setChargeRuleForm] = useState({
    chargeCodeId: '', ruleType: 'Tax' as 'Tax' | 'ServiceCharge',
    calculationType: 'Percentage' as 'Percentage' | 'FixedPerNight',
    calculationBasis: 'RoomRevenue' as 'RoomRevenue' | 'PrecedingCharges',
    rate: '', effectiveFrom: localDate(), effectiveTo: '', isInclusive: false, sequence: '1',
  });
  const [guestForm, setGuestForm] = useState({
    firstName: '', lastName: '', email: '', phone: '', nationality: '',
  });
  const [reservationForm, setReservationForm] = useState({
    guestId: '', roomTypeId: '', checkIn: localDate(), checkOut: dateOffset(1),
    adults: '1', children: '0', roomId: '', ratePlanId: '', reservationGroupId: '',
  });
  const [taskForm, setTaskForm] = useState({ roomId: '', priority: 'Normal' });

  const load = useCallback(async () => {
    if (!venueId) return;
    setLoading(true);
    setError(null);
    try {
      const [typeRows, roomRows, guestPage, reservationPage, taskPage, planRows, codeRows, ruleRows, accountRows, corporateRows, groupRows] = await Promise.all([
        hotelPmsApi.roomTypes(venueId),
        hotelPmsApi.rooms(venueId),
        hotelPmsApi.guests(),
        hotelPmsApi.reservations(venueId, { from: localDate() }),
        hotelPmsApi.housekeeping(venueId),
        hotelPmsApi.ratePlans(venueId),
        hotelPmsApi.chargeCodes(venueId),
        hotelPmsApi.chargeRules(venueId),
        financeApi.accounts(venueId),
        hotelPmsApi.corporateAccounts(),
        hotelPmsApi.reservationGroups(venueId),
      ]);
      setRoomTypes(typeRows);
      setRooms(roomRows);
      setGuests(guestPage.items);
      setCorporateAccounts(corporateRows);
      setReservationGroups(groupRows);
      setReservations(reservationPage.items);
      setTasks(taskPage.items);
      setRatePlans(planRows);
      setChargeCodes(codeRows);
      setChargeRules(ruleRows);
      setGlAccounts(accountRows.filter(account => account.isActive));
      setRoomForm(current => ({
        ...current,
        roomTypeId: current.roomTypeId || typeRows[0]?.id || '',
      }));
      setRatePlanForm(current => ({
        ...current,
        code: current.code || `RATE-${planRows.length + 1}`,
      }));
      setSeasonalRateForm(current => ({
        ...current,
        ratePlanId: current.ratePlanId || planRows[0]?.id || '',
        roomTypeId: current.roomTypeId || typeRows[0]?.id || '',
      }));
      setChargeCodeForm(current => ({
        ...current,
        glAccountId: current.glAccountId || accountRows.find(account => account.isActive && account.accountType === 'Revenue')?.id || '',
      }));
      setChargeRuleForm(current => ({
        ...current,
        chargeCodeId: codeRows.some(code =>
          code.id === current.chargeCodeId &&
          code.category === (current.ruleType === 'Tax' ? 'Tax' : 'ServiceCharge'))
          ? current.chargeCodeId
          : codeRows.find(code =>
            code.category === (current.ruleType === 'Tax' ? 'Tax' : 'ServiceCharge'))?.id || '',
      }));
      setReservationForm(current => ({
        ...current,
        guestId: current.guestId || guestPage.items[0]?.id || '',
        roomTypeId: current.roomTypeId || typeRows[0]?.id || '',
        ratePlanId: current.ratePlanId || planRows[0]?.id || '',
        reservationGroupId: current.reservationGroupId || '',
      }));
      setProfileGuestId(current => current || guestPage.items[0]?.id || '');
      setMergeForm(current => ({
        ...current,
        sourceGuestId: current.sourceGuestId || guestPage.items[0]?.id || '',
        targetGuestId: current.targetGuestId || guestPage.items[1]?.id || '',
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

  useEffect(() => {
    let active = true;
    void hotelPmsApi.guests(guestSearch)
      .then(page => { if (active) setGuests(page.items); })
      .catch(caught => {
        if (active) setError(caught instanceof Error ? caught.message : 'Guest profiles could not be searched.');
      });
    return () => { active = false; };
  }, [guestSearch]);

  useEffect(() => {
    const guest = guests.find(item => item.id === profileGuestId);
    if (!guest) return;
    setProfileForm({
      preferencesJson: guest.preferencesJson || '{}',
      corporateAccountId: guest.corporateAccountId || '',
    });
  }, [guests, profileGuestId]);

  useEffect(() => {
    if (!seasonalRateForm.ratePlanId) {
      setSeasonalRates([]);
      return;
    }
    let active = true;
    void hotelPmsApi.seasonalRates(seasonalRateForm.ratePlanId)
      .then(rows => { if (active) setSeasonalRates(rows); })
      .catch(caught => {
        if (active) setError(caught instanceof Error ? caught.message : 'Seasonal rates could not be loaded.');
      });
    return () => { active = false; };
  }, [seasonalRateForm.ratePlanId]);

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
        ratePlanId: reservationForm.ratePlanId || undefined,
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
  }, [venueId, reservationForm.checkIn, reservationForm.checkOut, reservationForm.roomTypeId, reservationForm.adults, reservationForm.children, reservationForm.ratePlanId]);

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
      amenities: roomTypeForm.amenities.split(',').map(value => value.trim()).filter(Boolean),
    }), 'Room type created.');
    if (success) setRoomTypeForm({ name: '', baseRate: '', capacity: '2', amenities: '' });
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
      features: roomForm.features.split(',').map(value => value.trim()).filter(Boolean),
    }), 'Room created.');
    if (success) setRoomForm(current => ({ ...current, roomNumber: '', floor: '', features: '' }));
  };

  const createRatePlan = async () => {
    if (!venueId) return;
    const feeRule = (type: string, value: string) => {
      if (!type) return null;
      return type === 'Fixed' || type === 'PercentageOfStay'
        ? { type, amount: Number(value) }
        : { type };
    };
    const hasCancellationPolicy = Boolean(ratePlanForm.cancellationFeeType || ratePlanForm.noShowFeeType);
    const cancellationPolicyJson = hasCancellationPolicy
      ? JSON.stringify({
        version: 1,
        freeCancellationDaysBeforeCheckIn: Number(ratePlanForm.freeCancellationDays) || 0,
        cancellationFee: feeRule(ratePlanForm.cancellationFeeType, ratePlanForm.cancellationFeeAmount),
        noShowFee: feeRule(ratePlanForm.noShowFeeType, ratePlanForm.noShowFeeAmount),
      })
      : null;
    const depositPolicyJson = ratePlanForm.depositAmount.trim()
      ? JSON.stringify({
        version: 1,
        calculationType: ratePlanForm.depositCalculationType,
        amount: Number(ratePlanForm.depositAmount),
        collectionTiming: ratePlanForm.depositCollectionTiming,
        dueDaysBeforeCheckIn: ratePlanForm.depositCollectionTiming === 'DaysBeforeCheckIn'
          ? Number(ratePlanForm.depositDueDaysBeforeCheckIn)
          : null,
      })
      : null;
    const success = await runAction(() => hotelPmsApi.createRatePlan({
      venueId,
      code: ratePlanForm.code,
      name: ratePlanForm.name,
      effectiveFrom: ratePlanForm.effectiveFrom,
      effectiveTo: ratePlanForm.effectiveTo || null,
      cancellationPolicyJson,
      depositPolicyJson,
    }), 'Rate plan created.');
    if (success) setRatePlanForm(current => ({
      ...current,
      code: '', name: '', freeCancellationDays: '', cancellationFeeType: '',
      cancellationFeeAmount: '', noShowFeeType: '', noShowFeeAmount: '', depositAmount: '',
    }));
  };

  const createSeasonalRate = async () => {
    const success = await runAction(() => hotelPmsApi.createSeasonalRate({
      ratePlanId: seasonalRateForm.ratePlanId,
      roomTypeId: seasonalRateForm.roomTypeId,
      effectiveFrom: seasonalRateForm.effectiveFrom,
      effectiveTo: seasonalRateForm.effectiveTo,
      nightlyRate: Number(seasonalRateForm.nightlyRate),
      minimumNights: Number(seasonalRateForm.minimumNights),
    }), 'Seasonal rate created.');
    if (success) setSeasonalRateForm(current => ({ ...current, nightlyRate: '' }));
  };

  const createChargeCode = async () => {
    if (!venueId) return;
    const success = await runAction(() => hotelPmsApi.createChargeCode({
      venueId,
      ...chargeCodeForm,
    }), 'Charge code created.');
    if (success) setChargeCodeForm(current => ({
      ...current, code: '', name: '', isTaxable: false, requiresApprovalForAdjustment: true,
    }));
  };

  const createChargeRule = async () => {
    if (!venueId) return;
    const success = await runAction(() => hotelPmsApi.createChargeRule({
      venueId,
      ...chargeRuleForm,
      rate: Number(chargeRuleForm.rate),
      effectiveTo: chargeRuleForm.effectiveTo || null,
      sequence: Number(chargeRuleForm.sequence),
    }), 'Tax/service charge rule created.');
    if (success) setChargeRuleForm(current => ({ ...current, rate: '' }));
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
      setProfileGuestId(created.id);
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
      ratePlanId: reservationForm.ratePlanId || undefined,
      reservationGroupId: reservationForm.reservationGroupId || undefined,
    }), 'Reservation created.');
    if (success) {
      setReservationForm(current => ({ ...current, roomId: '' }));
      setAvailableRooms([]);
    }
  };

  const beginReservationEdit = (reservation: HotelReservationDto) => {
    setEditingReservation(reservation);
    setReservationEditForm({
      checkIn: reservation.checkIn,
      checkOut: reservation.checkOut,
      adults: String(reservation.adults),
      children: String(reservation.children),
      ratePlanId: reservation.ratePlanId || '',
    });
  };

  const saveReservationEdit = async () => {
    if (!editingReservation) return;
    const success = await runAction(() => hotelPmsApi.modifyReservation(editingReservation.id, {
      checkIn: reservationEditForm.checkIn,
      checkOut: reservationEditForm.checkOut,
      adults: Number(reservationEditForm.adults),
      children: Number(reservationEditForm.children),
      ratePlanId: reservationEditForm.ratePlanId || undefined,
    }), 'Reservation updated.');
    if (success) setEditingReservation(null);
  };

  const moveReservationRoom = (reservation: HotelReservationDto) => {
    if (!moveRoomId) return;
    void runAction(() => hotelPmsApi.moveReservationRoom(reservation.id, moveRoomId), 'Guest moved to the selected room.');
  };

  const createCorporateAccount = async () => {
    const success = await runAction(() => hotelPmsApi.createCorporateAccount({
      ...corporateAccountForm,
      billingEmail: corporateAccountForm.billingEmail || undefined,
    }), 'Corporate account created.');
    if (success) setCorporateAccountForm({ code: '', name: '', billingEmail: '' });
  };

  const createReservationGroup = async () => {
    if (!venueId) return;
    const success = await runAction(() => hotelPmsApi.createReservationGroup({
      idempotencyKey: newIdempotencyKey(),
      venueId,
      organizerGuestId: reservationGroupForm.organizerGuestId || undefined,
      code: reservationGroupForm.code,
      name: reservationGroupForm.name,
    }), 'Reservation group created.');
    if (success) setReservationGroupForm({ code: '', name: '', organizerGuestId: '' });
  };

  const saveGuestProfile = async () => {
    if (!profileGuestId) return;
    await runAction(() => hotelPmsApi.updateGuestProfile(profileGuestId, {
      preferencesJson: profileForm.preferencesJson,
      corporateAccountId: profileForm.corporateAccountId || undefined,
    }), 'Guest preferences and corporate link saved.');
  };

  const mergeGuestProfiles = async () => {
    const success = await runAction(
      () => hotelPmsApi.mergeGuests(mergeForm.sourceGuestId, mergeForm.targetGuestId),
      'Guest profiles merged; reservations were reassigned to the surviving profile.',
    );
    if (success) setMergeForm({ sourceGuestId: '', targetGuestId: '' });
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
  const chargeAccountOptions = glAccounts.filter(account => (
    chargeCodeForm.category === 'Tax' || chargeCodeForm.category === 'DepositLiability'
      ? account.accountType === 'Liability'
      : account.accountType === 'Revenue'
  ));
  const ruleChargeCodeOptions = chargeCodes.filter(code =>
    code.category === (chargeRuleForm.ruleType === 'Tax' ? 'Tax' : 'ServiceCharge'));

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
            <div className="grid gap-3 sm:grid-cols-2">
              <input className={inputClass} placeholder="Type name" value={roomTypeForm.name} onChange={event => setRoomTypeForm({ ...roomTypeForm, name: event.target.value })} />
              <input className={inputClass} type="number" min="0" step="0.01" placeholder="Nightly rate" value={roomTypeForm.baseRate} onChange={event => setRoomTypeForm({ ...roomTypeForm, baseRate: event.target.value })} />
              <input className={inputClass} type="number" min="1" placeholder="Capacity" value={roomTypeForm.capacity} onChange={event => setRoomTypeForm({ ...roomTypeForm, capacity: event.target.value })} />
              <input className={inputClass} placeholder="Amenities (comma separated)" value={roomTypeForm.amenities} onChange={event => setRoomTypeForm({ ...roomTypeForm, amenities: event.target.value })} />
            </div>
            <button className="btn-primary flex items-center gap-2" onClick={() => void createRoomType()} disabled={saving || !roomTypeForm.name.trim() || roomTypeForm.baseRate === ''}>
              <Plus size={16} /> Add room type
            </button>
            <div className="divide-y divide-gray-100">
              {roomTypes.map(type => (
                <div key={type.id} className="flex justify-between py-3 text-sm">
                  <span>
                    {type.name} · sleeps {type.capacity}
                    {type.amenitiesJson !== '[]' && (
                      <span className="block text-xs text-gray-500">{displayStringList(type.amenitiesJson)}</span>
                    )}
                  </span>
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
              <input className={inputClass} placeholder="Features (comma separated)" value={roomForm.features} onChange={event => setRoomForm({ ...roomForm, features: event.target.value })} />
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

      {!loading && tab === 'setup' && (
        <div className="space-y-6">
          <section className="card space-y-4">
            <div>
              <h3 className="font-semibold text-gray-900">Rate plans and effective-dated rates</h3>
              <p className="mt-1 text-sm text-gray-500">A seasonal rate must cover every night in a quoted stay.</p>
            </div>
            <div className="grid gap-3 md:grid-cols-3">
              <input className={inputClass} placeholder="Plan code" value={ratePlanForm.code} onChange={event => setRatePlanForm({ ...ratePlanForm, code: event.target.value })} />
              <input className={inputClass} placeholder="Plan name" value={ratePlanForm.name} onChange={event => setRatePlanForm({ ...ratePlanForm, name: event.target.value })} />
              <input className={inputClass} type="date" aria-label="Rate plan effective from" value={ratePlanForm.effectiveFrom} onChange={event => setRatePlanForm({ ...ratePlanForm, effectiveFrom: event.target.value })} />
              <input className={inputClass} type="date" aria-label="Rate plan effective to (optional)" value={ratePlanForm.effectiveTo} onChange={event => setRatePlanForm({ ...ratePlanForm, effectiveTo: event.target.value })} />
              <button className="btn-primary md:col-span-2" onClick={() => void createRatePlan()} disabled={
                saving || !venueId || !ratePlanForm.code.trim() || !ratePlanForm.name.trim() ||
                (['Fixed', 'PercentageOfStay'].includes(ratePlanForm.cancellationFeeType) && !ratePlanForm.cancellationFeeAmount) ||
                (['Fixed', 'PercentageOfStay'].includes(ratePlanForm.noShowFeeType) && !ratePlanForm.noShowFeeAmount) ||
                Boolean(ratePlanForm.depositAmount && Number(ratePlanForm.depositAmount) <= 0)
              }>Add rate plan</button>
            </div>
            <div className="grid gap-3 rounded-lg border border-gray-100 p-3 md:grid-cols-3">
              <h4 className="font-medium md:col-span-3">Cancellation and no-show policy</h4>
              <input className={inputClass} type="number" min="0" max="365" placeholder="Free cancellation days before check-in" value={ratePlanForm.freeCancellationDays} onChange={event => setRatePlanForm({ ...ratePlanForm, freeCancellationDays: event.target.value })} />
              <select className={inputClass} value={ratePlanForm.cancellationFeeType} onChange={event => setRatePlanForm({ ...ratePlanForm, cancellationFeeType: event.target.value })}>
                <option value="">No cancellation fee</option><option value="Fixed">Fixed amount</option>
                <option value="FirstNight">First night</option><option value="FullStay">Full stay</option>
                <option value="PercentageOfStay">Percentage of stay</option>
              </select>
              {['Fixed', 'PercentageOfStay'].includes(ratePlanForm.cancellationFeeType) && (
                <input className={inputClass} type="number" min="0.01" step="0.01" placeholder={ratePlanForm.cancellationFeeType === 'Fixed' ? 'Cancellation fee amount' : 'Cancellation fee percent'} value={ratePlanForm.cancellationFeeAmount} onChange={event => setRatePlanForm({ ...ratePlanForm, cancellationFeeAmount: event.target.value })} />
              )}
              <select className={inputClass} value={ratePlanForm.noShowFeeType} onChange={event => setRatePlanForm({ ...ratePlanForm, noShowFeeType: event.target.value })}>
                <option value="">No no-show fee</option><option value="Fixed">Fixed amount</option>
                <option value="FirstNight">First night</option><option value="FullStay">Full stay</option>
                <option value="PercentageOfStay">Percentage of stay</option>
              </select>
              {['Fixed', 'PercentageOfStay'].includes(ratePlanForm.noShowFeeType) && (
                <input className={inputClass} type="number" min="0.01" step="0.01" placeholder={ratePlanForm.noShowFeeType === 'Fixed' ? 'No-show fee amount' : 'No-show fee percent'} value={ratePlanForm.noShowFeeAmount} onChange={event => setRatePlanForm({ ...ratePlanForm, noShowFeeAmount: event.target.value })} />
              )}
              <p className="text-xs text-gray-500 md:col-span-3">Fees are configured per plan, evaluated using the venue time zone, and added to the folio for later Finance posting.</p>
            </div>
            <div className="grid gap-3 rounded-lg border border-gray-100 p-3 md:grid-cols-4">
              <h4 className="font-medium md:col-span-4">Reservation deposit requirement</h4>
              <select className={inputClass} value={ratePlanForm.depositCalculationType} onChange={event => setRatePlanForm({ ...ratePlanForm, depositCalculationType: event.target.value })}>
                <option value="Fixed">Fixed amount</option><option value="PercentageOfStay">Percentage of stay</option>
              </select>
              <input className={inputClass} type="number" min="0.01" step="0.01" placeholder="Deposit amount / percent" value={ratePlanForm.depositAmount} onChange={event => setRatePlanForm({ ...ratePlanForm, depositAmount: event.target.value })} />
              <select className={inputClass} value={ratePlanForm.depositCollectionTiming} onChange={event => setRatePlanForm({ ...ratePlanForm, depositCollectionTiming: event.target.value })}>
                <option value="AtBooking">Due at booking</option><option value="DaysBeforeCheckIn">Due before check-in</option>
                <option value="AtCheckIn">Due at check-in</option>
              </select>
              {ratePlanForm.depositCollectionTiming === 'DaysBeforeCheckIn' && (
                <input className={inputClass} type="number" min="0" max="365" placeholder="Days before check-in" value={ratePlanForm.depositDueDaysBeforeCheckIn} onChange={event => setRatePlanForm({ ...ratePlanForm, depositDueDaysBeforeCheckIn: event.target.value })} />
              )}
              <p className="text-xs text-gray-500 md:col-span-4">Leave the amount blank for no deposit. Collection remains a separate liability-posting step.</p>
            </div>
            <div className="grid gap-3 rounded-lg border border-gray-100 p-3 md:grid-cols-3">
              <select className={inputClass} value={seasonalRateForm.ratePlanId} onChange={event => setSeasonalRateForm({ ...seasonalRateForm, ratePlanId: event.target.value })}>
                <option value="">Select rate plan</option>
                {ratePlans.map(plan => <option key={plan.id} value={plan.id}>{plan.code} · {plan.name}</option>)}
              </select>
              <select className={inputClass} value={seasonalRateForm.roomTypeId} onChange={event => setSeasonalRateForm({ ...seasonalRateForm, roomTypeId: event.target.value })}>
                <option value="">Select room type</option>
                {roomTypes.map(type => <option key={type.id} value={type.id}>{type.name}</option>)}
              </select>
              <input className={inputClass} type="number" min="0" step="0.01" placeholder="Nightly rate" value={seasonalRateForm.nightlyRate} onChange={event => setSeasonalRateForm({ ...seasonalRateForm, nightlyRate: event.target.value })} />
              <input className={inputClass} type="date" aria-label="Seasonal rate from" value={seasonalRateForm.effectiveFrom} onChange={event => setSeasonalRateForm({ ...seasonalRateForm, effectiveFrom: event.target.value })} />
              <input className={inputClass} type="date" aria-label="Seasonal rate through" value={seasonalRateForm.effectiveTo} onChange={event => setSeasonalRateForm({ ...seasonalRateForm, effectiveTo: event.target.value })} />
              <input className={inputClass} type="number" min="1" placeholder="Minimum nights" value={seasonalRateForm.minimumNights} onChange={event => setSeasonalRateForm({ ...seasonalRateForm, minimumNights: event.target.value })} />
              <button className="btn-primary md:col-span-3" onClick={() => void createSeasonalRate()} disabled={saving || !seasonalRateForm.ratePlanId || !seasonalRateForm.roomTypeId || !seasonalRateForm.nightlyRate}>Add seasonal rate</button>
            </div>
            <div className="overflow-x-auto">
              <table className="w-full text-left text-sm">
                <thead><tr className="border-b text-xs uppercase text-gray-500"><th className="py-2">Room type</th><th>Effective dates</th><th>Rate/night</th><th>Minimum stay</th></tr></thead>
                <tbody className="divide-y divide-gray-100">
                  {seasonalRates.map(rate => (
                    <tr key={rate.id}><td className="py-2">{rate.roomTypeName}</td><td>{rate.effectiveFrom} – {rate.effectiveTo}</td><td>{rate.currencyCode} {rate.nightlyRate.toFixed(2)}</td><td>{rate.minimumNights} nights</td></tr>
                  ))}
                  {seasonalRates.length === 0 && <tr><td className="py-3 text-gray-500" colSpan={4}>No seasonal rates for the selected plan.</td></tr>}
                </tbody>
              </table>
            </div>
          </section>

          <section className="card space-y-4">
            <div>
              <h3 className="font-semibold text-gray-900">Charge codes and ledger mapping</h3>
              <p className="mt-1 text-sm text-gray-500">Only active ledger accounts of the required revenue or liability type are available.</p>
            </div>
            <div className="grid gap-3 md:grid-cols-3">
              <input className={inputClass} placeholder="Charge code" value={chargeCodeForm.code} onChange={event => setChargeCodeForm({ ...chargeCodeForm, code: event.target.value })} />
              <input className={inputClass} placeholder="Description" value={chargeCodeForm.name} onChange={event => setChargeCodeForm({ ...chargeCodeForm, name: event.target.value })} />
              <select className={inputClass} value={chargeCodeForm.category} onChange={event => setChargeCodeForm({ ...chargeCodeForm, category: event.target.value })}>
                <option value="RoomRevenue">Room revenue</option><option value="OtherRevenue">Other revenue</option>
                <option value="ServiceCharge">Service charge</option><option value="Tax">Tax liability</option>
                <option value="DepositLiability">Deposit liability</option>
              </select>
              <select className={inputClass} value={chargeCodeForm.glAccountId} onChange={event => setChargeCodeForm({ ...chargeCodeForm, glAccountId: event.target.value })}>
                <option value="">Select GL account</option>
                {chargeAccountOptions.map(account => <option key={account.id} value={account.id}>{account.code} · {account.name}</option>)}
              </select>
              <label className="flex items-center gap-2 text-sm text-gray-700"><input type="checkbox" checked={chargeCodeForm.isTaxable} onChange={event => setChargeCodeForm({ ...chargeCodeForm, isTaxable: event.target.checked })} /> Taxable</label>
              <label className="flex items-center gap-2 text-sm text-gray-700"><input type="checkbox" checked={chargeCodeForm.requiresApprovalForAdjustment} onChange={event => setChargeCodeForm({ ...chargeCodeForm, requiresApprovalForAdjustment: event.target.checked })} /> Require adjustment approval</label>
              <button className="btn-primary md:col-span-3" onClick={() => void createChargeCode()} disabled={saving || !chargeCodeForm.code.trim() || !chargeCodeForm.name.trim() || !chargeCodeForm.glAccountId}>Add charge code</button>
            </div>
            <div className="divide-y divide-gray-100">
              {chargeCodes.map(code => (
                <div key={code.id} className="flex flex-wrap justify-between gap-2 py-2 text-sm">
                  <span>{code.code} · {code.name} <span className="text-gray-500">({code.category})</span></span>
                  <span>{code.accountCode} · {code.accountName}</span>
                </div>
              ))}
              {chargeCodes.length === 0 && <p className="py-2 text-sm text-gray-500">No charge codes configured.</p>}
            </div>
          </section>

          <section className="card space-y-4">
            <div>
              <h3 className="font-semibold text-gray-900">Tax and service-charge rules</h3>
              <p className="mt-1 text-sm text-gray-500">Rules are effective-dated and ordered for later folio calculation.</p>
            </div>
            <div className="grid gap-3 md:grid-cols-3">
              <select className={inputClass} value={chargeRuleForm.chargeCodeId} onChange={event => setChargeRuleForm({ ...chargeRuleForm, chargeCodeId: event.target.value })}>
                <option value="">Select charge code</option>
                {ruleChargeCodeOptions.map(code => <option key={code.id} value={code.id}>{code.code} · {code.name}</option>)}
              </select>
              <select className={inputClass} value={chargeRuleForm.ruleType} onChange={event => {
                const ruleType = event.target.value as 'Tax' | 'ServiceCharge';
                const compatibleCode = chargeCodes.find(code => code.category === (ruleType === 'Tax' ? 'Tax' : 'ServiceCharge'));
                setChargeRuleForm(current => ({
                  ...current, ruleType, chargeCodeId: compatibleCode?.id || '',
                }));
              }}>
                <option value="Tax">Tax</option><option value="ServiceCharge">Service charge</option>
              </select>
              <select className={inputClass} value={chargeRuleForm.calculationType} onChange={event => setChargeRuleForm({ ...chargeRuleForm, calculationType: event.target.value as 'Percentage' | 'FixedPerNight' })}>
                <option value="Percentage">Percentage</option><option value="FixedPerNight">Fixed per night</option>
              </select>
              <select className={inputClass} value={chargeRuleForm.calculationBasis} onChange={event => setChargeRuleForm({ ...chargeRuleForm, calculationBasis: event.target.value as 'RoomRevenue' | 'PrecedingCharges' })}>
                <option value="RoomRevenue">Room revenue</option><option value="PrecedingCharges">Preceding charges</option>
              </select>
              <input className={inputClass} type="number" min="0" step="0.01" placeholder="Rate / amount" value={chargeRuleForm.rate} onChange={event => setChargeRuleForm({ ...chargeRuleForm, rate: event.target.value })} />
              <input className={inputClass} type="number" min="1" placeholder="Sequence" value={chargeRuleForm.sequence} onChange={event => setChargeRuleForm({ ...chargeRuleForm, sequence: event.target.value })} />
              <input className={inputClass} type="date" aria-label="Rule effective from" value={chargeRuleForm.effectiveFrom} onChange={event => setChargeRuleForm({ ...chargeRuleForm, effectiveFrom: event.target.value })} />
              <input className={inputClass} type="date" aria-label="Rule effective to (optional)" value={chargeRuleForm.effectiveTo} onChange={event => setChargeRuleForm({ ...chargeRuleForm, effectiveTo: event.target.value })} />
              <label className="flex items-center gap-2 text-sm text-gray-700"><input type="checkbox" checked={chargeRuleForm.isInclusive} onChange={event => setChargeRuleForm({ ...chargeRuleForm, isInclusive: event.target.checked })} /> Tax-inclusive</label>
              <button className="btn-primary md:col-span-3" onClick={() => void createChargeRule()} disabled={saving || !chargeRuleForm.chargeCodeId || !chargeRuleForm.rate}>Add rule</button>
            </div>
            <div className="divide-y divide-gray-100">
              {chargeRules.map(rule => (
                <div key={rule.id} className="flex flex-wrap justify-between gap-2 py-2 text-sm">
                  <span>{rule.chargeCode} · {rule.ruleType} · {rule.calculationType} {rule.rate}</span>
                  <span>{rule.effectiveFrom}{rule.effectiveTo ? ` – ${rule.effectiveTo}` : ''} · order {rule.sequence}</span>
                </div>
              ))}
              {chargeRules.length === 0 && <p className="py-2 text-sm text-gray-500">No tax or service-charge rules configured.</p>}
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
              <select className={inputClass} value={reservationForm.ratePlanId} onChange={event => setReservationForm({ ...reservationForm, ratePlanId: event.target.value })}>
                <option value="">Base room rate</option>
                {ratePlans.map(plan => <option key={plan.id} value={plan.id}>{plan.code} · {plan.name}</option>)}
              </select>
              <select className={inputClass} value={reservationForm.reservationGroupId} onChange={event => setReservationForm({ ...reservationForm, reservationGroupId: event.target.value })}>
                <option value="">Individual booking</option>
                {reservationGroups.map(group => <option key={group.id} value={group.id}>{group.code} · {group.name}</option>)}
              </select>
              <input className={inputClass} type="date" value={reservationForm.checkIn} onChange={event => setReservationForm({ ...reservationForm, checkIn: event.target.value })} />
              <input className={inputClass} type="date" value={reservationForm.checkOut} onChange={event => setReservationForm({ ...reservationForm, checkOut: event.target.value })} />
              <input className={inputClass} type="number" min="1" value={reservationForm.adults} aria-label="Adults" onChange={event => setReservationForm({ ...reservationForm, adults: event.target.value })} />
              <input className={inputClass} type="number" min="0" value={reservationForm.children} aria-label="Children" onChange={event => setReservationForm({ ...reservationForm, children: event.target.value })} />
              <select className={inputClass} value={reservationForm.roomId} onChange={event => setReservationForm({ ...reservationForm, roomId: event.target.value })}>
                <option value="">Select available room</option>
                {availableRooms.map(room => <option key={room.roomId} value={room.roomId}>
                  {room.roomNumber} · {room.roomTypeName} · {room.currencyCode} {room.nightlyRate.toFixed(2)}/night
                  {room.stayTotal != null ? ` · stay ${room.currencyCode} ${room.stayTotal.toFixed(2)}` : ''} · capacity {room.capacity}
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

          <section className="card space-y-4">
            <div>
              <h3 className="font-semibold text-gray-900">Guest profiles</h3>
              <p className="mt-1 text-sm text-gray-500">Search guests, maintain non-sensitive preference data, and link corporate accounts.</p>
            </div>
            <input className={inputClass} placeholder="Search name, email, or phone" value={guestSearch} onChange={event => setGuestSearch(event.target.value)} />
            <div className="grid gap-3 md:grid-cols-2">
              <select className={inputClass} value={profileGuestId} onChange={event => setProfileGuestId(event.target.value)}>
                <option value="">Select guest profile</option>
                {guests.map(guest => <option key={guest.id} value={guest.id}>{guest.firstName} {guest.lastName}{guest.email ? ` · ${guest.email}` : ''}</option>)}
              </select>
              <select className={inputClass} value={profileForm.corporateAccountId} onChange={event => setProfileForm({ ...profileForm, corporateAccountId: event.target.value })}>
                <option value="">No corporate account</option>
                {corporateAccounts.map(account => <option key={account.id} value={account.id}>{account.code} · {account.name}</option>)}
              </select>
              <textarea
                className={`${inputClass} min-h-24 md:col-span-2`}
                aria-label="Guest preferences JSON"
                value={profileForm.preferencesJson}
                onChange={event => setProfileForm({ ...profileForm, preferencesJson: event.target.value })}
              />
              <button className="btn-primary md:col-span-2" onClick={() => void saveGuestProfile()} disabled={saving || !profileGuestId}>Save guest profile</button>
            </div>
            <details className="rounded-lg border border-gray-200 p-3">
              <summary className="cursor-pointer text-sm font-medium">Add corporate account</summary>
              <div className="mt-3 grid gap-3 md:grid-cols-3">
                <input className={inputClass} placeholder="Account code" value={corporateAccountForm.code} onChange={event => setCorporateAccountForm({ ...corporateAccountForm, code: event.target.value })} />
                <input className={inputClass} placeholder="Company name" value={corporateAccountForm.name} onChange={event => setCorporateAccountForm({ ...corporateAccountForm, name: event.target.value })} />
                <input className={inputClass} type="email" placeholder="Billing email (optional)" value={corporateAccountForm.billingEmail} onChange={event => setCorporateAccountForm({ ...corporateAccountForm, billingEmail: event.target.value })} />
                <button className="btn-primary md:col-span-3" onClick={() => void createCorporateAccount()} disabled={saving || !corporateAccountForm.code.trim() || !corporateAccountForm.name.trim()}>Add corporate account</button>
              </div>
            </details>
            <details className="rounded-lg border border-gray-200 p-3">
              <summary className="cursor-pointer text-sm font-medium">Create reservation group</summary>
              <div className="mt-3 grid gap-3 md:grid-cols-4">
                <input className={inputClass} placeholder="Group code" value={reservationGroupForm.code} onChange={event => setReservationGroupForm({ ...reservationGroupForm, code: event.target.value })} />
                <input className={inputClass} placeholder="Group name" value={reservationGroupForm.name} onChange={event => setReservationGroupForm({ ...reservationGroupForm, name: event.target.value })} />
                <select className={inputClass} value={reservationGroupForm.organizerGuestId} onChange={event => setReservationGroupForm({ ...reservationGroupForm, organizerGuestId: event.target.value })}>
                  <option value="">No organizer profile</option>
                  {guests.map(guest => <option key={guest.id} value={guest.id}>{guest.firstName} {guest.lastName}</option>)}
                </select>
                <button className="btn-primary" onClick={() => void createReservationGroup()} disabled={saving || !reservationGroupForm.code.trim() || !reservationGroupForm.name.trim()}>Add group</button>
              </div>
            </details>
            <details className="rounded-lg border border-gray-200 p-3">
              <summary className="cursor-pointer text-sm font-medium">Merge duplicate profiles</summary>
              <p className="mt-2 text-xs text-gray-500">The target survives; reservations move to it. Conflicting corporate links or preference values must be resolved first.</p>
              <div className="mt-3 grid gap-3 md:grid-cols-3">
                <select className={inputClass} value={mergeForm.sourceGuestId} onChange={event => setMergeForm({ ...mergeForm, sourceGuestId: event.target.value })}>
                  <option value="">Duplicate profile to merge</option>
                  {guests.map(guest => <option key={guest.id} value={guest.id}>{guest.firstName} {guest.lastName}{guest.email ? ` · ${guest.email}` : ''}</option>)}
                </select>
                <select className={inputClass} value={mergeForm.targetGuestId} onChange={event => setMergeForm({ ...mergeForm, targetGuestId: event.target.value })}>
                  <option value="">Surviving profile</option>
                  {guests.map(guest => <option key={guest.id} value={guest.id}>{guest.firstName} {guest.lastName}{guest.email ? ` · ${guest.email}` : ''}</option>)}
                </select>
                <button className="btn-secondary" onClick={() => void mergeGuestProfiles()} disabled={saving || !mergeForm.sourceGuestId || !mergeForm.targetGuestId || mergeForm.sourceGuestId === mergeForm.targetGuestId}>Merge profiles</button>
              </div>
            </details>
          </section>

          <section className="card">
            <h3 className="mb-4 font-semibold text-gray-900">Reservations</h3>
            <div className="overflow-x-auto">
              <table className="w-full text-left text-sm">
                <thead><tr className="border-b text-xs uppercase text-gray-500"><th className="py-2">Guest</th><th>Room</th><th>Stay</th><th>Group</th><th>Status</th><th>Rate/night</th><th>Actions</th></tr></thead>
                <tbody className="divide-y divide-gray-100">
                  {reservations.map(reservation => (
                    <tr key={reservation.id}>
                      <td className="py-3">{reservation.guestFirstName} {reservation.guestLastName}</td>
                      <td>{reservation.roomNumber || 'Unassigned'}</td>
                      <td>{reservation.checkIn} – {reservation.checkOut}</td>
                      <td>{reservationGroups.find(group => group.id === reservation.reservationGroupId)?.name || '—'}</td>
                      <td>{reservation.status}</td>
                      <td>
                        {reservation.currencyCode} {reservation.roomRate.toFixed(2)}
                        {reservation.depositRequiredAmount ? (
                          <span className="block text-xs text-gray-500">
                            Deposit {reservation.depositCollectedAmount?.toFixed(2) || '0.00'} / {reservation.depositRequiredAmount.toFixed(2)}
                            {reservation.depositDueDate ? ` · due ${reservation.depositDueDate}` : ''}
                          </span>
                        ) : null}
                        {reservation.cancellationFeeAmount ? (
                          <span className="block text-xs text-gray-500">Fee {reservation.currencyCode} {reservation.cancellationFeeAmount.toFixed(2)}</span>
                        ) : null}
                      </td>
                      <td className="space-x-2 whitespace-nowrap">
                        {reservation.status === 'Reserved' && <>
                          <button className="text-brand-700 hover:underline" onClick={() => beginReservationEdit(reservation)} disabled={saving}>Edit</button>
                          <button className="text-brand-700 hover:underline" onClick={() => changeReservation(reservation, 'checkIn')} disabled={saving}>Check in</button>
                          <button className="text-red-700 hover:underline" onClick={() => changeReservation(reservation, 'cancel')} disabled={saving}>Cancel</button>
                          <button className="text-gray-600 hover:underline" onClick={() => changeReservation(reservation, 'noShow')} disabled={saving}>No-show</button>
                        </>}
                        {reservation.status === 'CheckedIn' && <>
                          <select
                            className="input-field py-1"
                            aria-label={`Move reservation ${reservation.id} to room`}
                            value={moveRoomId}
                            onChange={event => setMoveRoomId(event.target.value)}
                          >
                            <option value="">Move to room…</option>
                            {rooms.filter(room =>
                              room.status === 'VacantClean' &&
                              room.roomTypeId === rooms.find(current => current.id === reservation.roomId)?.roomTypeId)
                              .map(room => <option key={room.id} value={room.id}>{room.roomNumber}</option>)}
                          </select>
                          <button className="text-brand-700 hover:underline" onClick={() => moveReservationRoom(reservation)} disabled={saving || !moveRoomId}>Move</button>
                          <button className="text-brand-700 hover:underline" onClick={() => changeReservation(reservation, 'checkOut')} disabled={saving}>Check out</button>
                        </>}
                      </td>
                    </tr>
                  ))}
                  {reservations.length === 0 && <tr><td colSpan={7}><EmptyState icon={<CalendarCheck size={40} className="text-gray-300" />} title="No reservations" description="Create a guest profile and book an available room." /></td></tr>}
                </tbody>
              </table>
            </div>
          </section>
          {editingReservation && (
            <section className="card space-y-4">
              <div className="flex items-center justify-between gap-3">
                <h3 className="font-semibold text-gray-900">Modify reservation · {editingReservation.guestFirstName} {editingReservation.guestLastName}</h3>
                <button className="text-sm text-gray-500 hover:underline" onClick={() => setEditingReservation(null)}>Cancel edit</button>
              </div>
              <div className="grid gap-3 md:grid-cols-3">
                <input className={inputClass} type="date" aria-label="Modified check-in" value={reservationEditForm.checkIn} onChange={event => setReservationEditForm({ ...reservationEditForm, checkIn: event.target.value })} />
                <input className={inputClass} type="date" aria-label="Modified check-out" value={reservationEditForm.checkOut} onChange={event => setReservationEditForm({ ...reservationEditForm, checkOut: event.target.value })} />
                <select className={inputClass} value={reservationEditForm.ratePlanId} onChange={event => setReservationEditForm({ ...reservationEditForm, ratePlanId: event.target.value })}>
                  <option value="">Base room rate</option>
                  {ratePlans.map(plan => <option key={plan.id} value={plan.id}>{plan.code} · {plan.name}</option>)}
                </select>
                <input className={inputClass} type="number" min="1" aria-label="Modified adults" value={reservationEditForm.adults} onChange={event => setReservationEditForm({ ...reservationEditForm, adults: event.target.value })} />
                <input className={inputClass} type="number" min="0" aria-label="Modified children" value={reservationEditForm.children} onChange={event => setReservationEditForm({ ...reservationEditForm, children: event.target.value })} />
                <button className="btn-primary" onClick={() => void saveReservationEdit()} disabled={saving}>Save reservation changes</button>
              </div>
            </section>
          )}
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
