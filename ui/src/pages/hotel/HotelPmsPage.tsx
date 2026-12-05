import { confirmAction } from '../../components/shared';
import { useCallback, useEffect, useMemo, useState } from 'react';
import { BarChart3, BedDouble, CalendarCheck, ClipboardCheck, Plus, ReceiptText, RefreshCw, Settings2 } from 'lucide-react';
import {
  customersApi,
  financeApi,
  hotelPmsApi,
  venuesApi,
  type CustomerDto,
  type FinanceAccountDto,
  type HotelChargeCodeDto,
  type HotelChargeRuleDto,
  type HotelDepositAccountingSetupDto,
  type HotelCorporateAccountDto,
  type HotelFolioDetailsDto,
  type HotelNightAuditDto,
  type HotelOccupancyReportDto,
  type HotelArrivalsDeparturesReportDto,
  type HotelInHouseReportDto,
  type HotelRevenueByChargeCodeDto,
  type HotelCancellationReportDto,
  type HotelHousekeepingProductivityDto,
  type HotelFlashReportDto,
  type HotelGuestDto,
  type HotelRatePlanDto,
  type HotelReservationDto,
  type BookingPaymentStartDto,
  type PaymentCollectionOptionsDto,
  type HotelReservationGroupDto,
  type HotelRoomAvailabilityDto,
  type HotelRoomDto,
  type HotelRoomTypeDto,
  type HotelSeasonalRateDto,
  type HousekeepingTaskDto,
} from '../../lib/services';
import { EmptyState, LoadingSpinner, VenueSelector } from '../../components/shared';
import { useAuth } from '../../hooks/useAuth';
import { useApi } from '../../hooks/useApi';

type HotelTab = 'reservations' | 'rooms' | 'housekeeping' | 'setup' | 'folios' | 'reports';

function localDate(value = new Date(), timeZone?: string) {
  const options: Intl.DateTimeFormatOptions = {
    year: 'numeric',
    month: '2-digit',
    day: '2-digit',
  };
  if (timeZone) options.timeZone = timeZone;
  const parts = new Intl.DateTimeFormat('en-CA', options).formatToParts(value);
  const year = parts.find(part => part.type === 'year')?.value;
  const month = parts.find(part => part.type === 'month')?.value;
  const day = parts.find(part => part.type === 'day')?.value;
  if (!year || !month || !day) throw new Error('Could not determine the property-local date.');
  return `${year}-${month}-${day}`;
}

function dateOffset(days: number, value = new Date(), timeZone?: string) {
  const offsetDate = new Date(`${localDate(value, timeZone)}T00:00:00.000Z`);
  offsetDate.setUTCDate(offsetDate.getUTCDate() + days);
  return offsetDate.toISOString().slice(0, 10);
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

function HotelField({ label, children, className = '' }: { label: string; children: React.ReactNode; className?: string }) {
  return <label className={`block min-w-0 space-y-1.5 ${className}`}>
    <span className="block text-xs font-semibold leading-4 text-gray-600">{label}</span>
    {children}
  </label>;
}

const tabs: { id: HotelTab; label: string; icon: typeof BedDouble }[] = [
  { id: 'reservations', label: 'Reservations', icon: CalendarCheck },
  { id: 'rooms', label: 'Rooms', icon: BedDouble },
  { id: 'housekeeping', label: 'Housekeeping', icon: ClipboardCheck },
  { id: 'setup', label: 'Property setup', icon: Settings2 },
  { id: 'folios', label: 'Folios', icon: ReceiptText },
  { id: 'reports', label: 'Night audit & reports', icon: BarChart3 },
];

export function HotelPmsPage() {
  const { user } = useAuth();
  const isManager = user?.role === 'Owner' || user?.role === 'Manager';
  const jobRoles = user?.jobRoles ?? [];
  const canFrontDesk = isManager || jobRoles.includes('FrontDesk');
  const canHousekeep = isManager || jobRoles.includes('Housekeeping');
  const canFinance = isManager || jobRoles.includes('Finance');
  const housekeepingOnly = !isManager && canHousekeep && !canFrontDesk && !canFinance;
  const visibleTabs = isManager
    ? tabs
    : tabs.filter(({ id }) =>
      (id === 'reservations' && canFrontDesk)
      || (id === 'rooms' && (canFrontDesk || canHousekeep))
      || (id === 'housekeeping' && canHousekeep)
      || (id === 'folios' && (canFrontDesk || canFinance))
      || (id === 'reports' && canFinance));
  const [venueId, setVenueId] = useState('');
  const { data: selectedVenue, error: propertyError } = useApi(
    () => venueId ? venuesApi.get(venueId) : Promise.resolve(null),
    [venueId],
    !!venueId,
  );
  const venueTimeZone = selectedVenue?.timeZone || 'UTC';
  const venueLocalToday = selectedVenue ? localDate(new Date(), venueTimeZone) : localDate();
  const [tab, setTab] = useState<HotelTab>(housekeepingOnly ? 'housekeeping' : canFinance && !canFrontDesk && !isManager ? 'folios' : 'reservations');
  const [roomTypes, setRoomTypes] = useState<HotelRoomTypeDto[]>([]);
  const [rooms, setRooms] = useState<HotelRoomDto[]>([]);
  const [guests, setGuests] = useState<HotelGuestDto[]>([]);
  const [corporateAccounts, setCorporateAccounts] = useState<HotelCorporateAccountDto[]>([]);
  const [customers, setCustomers] = useState<CustomerDto[]>([]);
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
  const [corporateAccountForm, setCorporateAccountForm] = useState({
    code: '', name: '', billingEmail: '', customerId: '',
  });
  const [mergeForm, setMergeForm] = useState({ sourceGuestId: '', targetGuestId: '' });
  const [reservationGroupForm, setReservationGroupForm] = useState({ code: '', name: '', organizerGuestId: '' });
  const [depositCollectionForm, setDepositCollectionForm] = useState({
    assetAccountId: '', depositLiabilityChargeCodeId: '', paymentMethod: 'Card',
  });
  const [depositAccountingSetup, setDepositAccountingSetup] =
    useState<HotelDepositAccountingSetupDto | null>(null);
  const [selectedFolioId, setSelectedFolioId] = useState('');
  const [folioDetails, setFolioDetails] = useState<HotelFolioDetailsDto | null>(null);
  const [folioWindows, setFolioWindows] = useState<Awaited<ReturnType<typeof hotelPmsApi.folioWindows>>>([]);
  const [folioAssetAccountId, setFolioAssetAccountId] = useState('');
  const [folioPaymentForm, setFolioPaymentForm] = useState({ folioWindowId: '', amount: '', paymentMethod: 'Card' });
  const [depositApplicationForm, setDepositApplicationForm] = useState({ paymentId: '', amount: '' });
  const [refundForm, setRefundForm] = useState({ paymentId: '', amount: '', reason: '' });
  const [adjustmentForm, setAdjustmentForm] = useState({
    actionType: 'Adjustment' as 'Adjustment' | 'Void',
    folioWindowId: '', chargeCodeId: '', chargeId: '', amount: '', description: '', reason: '',
  });
  const [adjustmentDecisionReason, setAdjustmentDecisionReason] = useState('');
  const [postChargeForm, setPostChargeForm] = useState({
    folioWindowId: '', chargeCodeId: '', amount: '', description: '', businessDate: localDate(), adjustmentReason: '',
  });
  const [transferChargeForm, setTransferChargeForm] = useState<Record<string, { toWindowId: string; reason: string }>>({});
  const [cityLedgerDueDate, setCityLedgerDueDate] = useState(dateOffset(30));
  const [reportDate, setReportDate] = useState(localDate());
  const [reportData, setReportData] = useState<{
    occupancy: HotelOccupancyReportDto;
    arrivals: HotelArrivalsDeparturesReportDto;
    inHouse: HotelInHouseReportDto[];
    revenue: HotelRevenueByChargeCodeDto[];
    cancellations: HotelCancellationReportDto;
    housekeeping: HotelHousekeepingProductivityDto[];
    audit: HotelNightAuditDto | null;
    audits: HotelNightAuditDto[];
    flash: HotelFlashReportDto | null;
  } | null>(null);
  const [corporateCustomerSelections, setCorporateCustomerSelections] = useState<Record<string, string>>({});

  const [roomTypeForm, setRoomTypeForm] = useState({ name: '', baseRate: '', capacity: '2', amenities: '', overbookingLimitPercent: '0' });
  const [editingRoomTypeId, setEditingRoomTypeId] = useState<string | null>(null);
  const [roomForm, setRoomForm] = useState({
    roomTypeId: '', roomNumber: '', floor: '', initialStatus: 'VacantDirty', features: '', photoFile: null as File | null,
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
  const [editingSeasonalRateId, setEditingSeasonalRateId] = useState<string | null>(null);
  const [folioWindowForm, setFolioWindowForm] = useState({ name: '' });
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
  const [reservationCollectionForm, setReservationCollectionForm] = useState({
    channel: 'mobile_money' as 'mobile_money' | 'card',
    partnerCode: '', accountNumber: '', accountName: '', email: '',
    expiryDateMonth: '', expiryDateYear: '', cvv: '',
  });
  const selectedReservationRoom = availableRooms.find(room => room.roomId === reservationForm.roomId);
  const { data: reservationPaymentOptions, loading: reservationPaymentOptionsLoading, error: reservationPaymentOptionsError } = useApi<PaymentCollectionOptionsDto>(
    () => hotelPmsApi.paymentOptions(),
    [venueId],
    !!venueId && (selectedReservationRoom?.depositRequiredAmount ?? 0) > 0,
  );
  const [reservationPaymentResult, setReservationPaymentResult] = useState<BookingPaymentStartDto | null>(null);
  const matchingReservationPaymentPartners = useMemo(() => reservationPaymentOptions?.partners.filter(partner => {
    const type = partner.accountType.toLowerCase();
    return reservationCollectionForm.channel === 'card' ? type.includes('card') : type.includes('momo') || type.includes('mobile');
  }) ?? [], [reservationCollectionForm.channel, reservationPaymentOptions?.partners]);
  const [taskForm, setTaskForm] = useState({ roomId: '', priority: 'Normal' });

  useEffect(() => {
    if (!venueId || !selectedVenue) return;
    const today = localDate(new Date(), venueTimeZone);
    setReportDate(today);
    setPostChargeForm(current => ({ ...current, businessDate: today }));
    setReservationForm(current => ({
      ...current,
      checkIn: today,
      checkOut: dateOffset(1, new Date(), venueTimeZone),
    }));
  }, [venueId, selectedVenue, venueTimeZone]);

  const load = useCallback(async () => {
    if (!venueId) return;
    setLoading(true);
    setError(null);
    try {
      if (housekeepingOnly) {
        const [typeRows, roomRows, taskPage] = await Promise.all([
          hotelPmsApi.roomTypes(venueId),
          hotelPmsApi.rooms(venueId),
          hotelPmsApi.housekeeping(venueId),
        ]);
        setRoomTypes(typeRows);
        setRooms(roomRows);
        setTasks(taskPage.items);
        return;
      }

      const [typeRows, roomRows, guestPage, reservationPage, taskPage, planRows, codeRows, ruleRows, accountRows, corporateRows, groupRows, customerRows, depositMapping] = await Promise.all([
        hotelPmsApi.roomTypes(venueId),
        hotelPmsApi.rooms(venueId),
        hotelPmsApi.guests(),
        hotelPmsApi.reservations(venueId, { from: venueLocalToday }),
        hotelPmsApi.housekeeping(venueId),
        hotelPmsApi.ratePlans(venueId),
        hotelPmsApi.chargeCodes(venueId),
        hotelPmsApi.chargeRules(venueId),
        financeApi.accounts(venueId),
        hotelPmsApi.corporateAccounts(),
        hotelPmsApi.reservationGroups(venueId),
        canFrontDesk
          ? customersApi.list({ page: 1, pageSize: 100 })
          : Promise.resolve({ items: [], page: 1, pageSize: 100, totalCount: 0, totalPages: 0 }),
        hotelPmsApi.depositAccountingMapping(venueId),
      ]);
      setRoomTypes(typeRows);
      setRooms(roomRows);
      setGuests(guestPage.items);
      setCorporateAccounts(corporateRows);
      setCustomers(customerRows.items);
      setReservationGroups(groupRows);
      setReservations(reservationPage.items);
      setTasks(taskPage.items);
      setRatePlans(planRows);
      setChargeCodes(codeRows);
      setChargeRules(ruleRows);
      setGlAccounts(accountRows.filter(account => account.isActive));
      setDepositAccountingSetup(depositMapping);
      setFolioAssetAccountId(current => current || accountRows.find(account =>
        account.isActive && account.accountType === 'Asset' && account.normalBalance === 'Debit')?.id || '');
      setCorporateCustomerSelections(current => Object.fromEntries(
        corporateRows.map(account => [account.id, current[account.id] ?? account.customerId ?? '']),
      ));
      const depositAssetOptions = accountRows.filter(account => account.isActive
        && account.accountType === 'Asset' && account.normalBalance === 'Debit'
        && (account.venueId === null || account.venueId === venueId));
      const depositLiabilityOptions = codeRows.filter(code =>
        code.isActive && code.category === 'DepositLiability');
      const savedDepositMapping = depositMapping.mapping;
      const suggestedAssetAccountId = depositAssetOptions.some(account =>
        account.id === depositMapping.suggestedAssetAccountId)
        ? depositMapping.suggestedAssetAccountId : null;
      setDepositCollectionForm(current => ({
        ...current,
        assetAccountId: savedDepositMapping?.assetAccountId || suggestedAssetAccountId
          || (depositAssetOptions.some(account => account.id === current.assetAccountId)
            ? current.assetAccountId : depositAssetOptions[0]?.id || ''),
        depositLiabilityChargeCodeId: savedDepositMapping?.depositLiabilityChargeCodeId
          || (depositLiabilityOptions.some(code => code.id === current.depositLiabilityChargeCodeId)
            ? current.depositLiabilityChargeCodeId : depositLiabilityOptions[0]?.id || ''),
      }));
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
      setSelectedFolioId(current => current || reservationPage.items.find(reservation => reservation.folioId)?.folioId || '');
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
  }, [venueId, venueLocalToday, housekeepingOnly, canFrontDesk]);

  const refreshFolio = useCallback(async () => {
    if (!selectedFolioId) {
      setFolioDetails(null);
      setFolioWindows([]);
      return;
    }
    try {
      const [details, windows] = await Promise.all([
        hotelPmsApi.folioDetails(selectedFolioId),
        hotelPmsApi.folioWindows(selectedFolioId),
      ]);
      setFolioDetails(details);
      setFolioWindows(windows);
      setFolioPaymentForm(current => ({
        ...current,
        folioWindowId: windows.some(window => window.id === current.folioWindowId)
          ? current.folioWindowId
          : windows.find(window => window.status === 'Open')?.id || '',
      }));
      setDepositApplicationForm(current => ({
        ...current,
        paymentId: details.payments.find(payment =>
          payment.isDeposit && payment.status === 'Posted' &&
          payment.amount > payment.refundedAmount + payment.appliedDepositAmount)?.id || '',
      }));
      setRefundForm(current => ({
        ...current,
        paymentId: details.payments.find(payment =>
          payment.status === 'Posted' && payment.amount > payment.refundedAmount)?.id || '',
      }));
      setAdjustmentForm(current => ({
        ...current,
        folioWindowId: windows.find(window => window.status === 'Open')?.id || '',
        chargeCodeId: current.chargeCodeId || chargeCodes.find(code =>
          code.isActive && code.requiresApprovalForAdjustment &&
          !['Tax', 'DepositLiability'].includes(code.category))?.id || '',
      }));
    } catch (caught) {
      setError(caught instanceof Error ? caught.message : 'Folio details could not be loaded.');
    }
  }, [selectedFolioId, chargeCodes]);

  const loadReportData = useCallback(async () => {
    if (!canFinance || !venueId || !reportDate) return;
    setError(null);
    try {
      const [occupancy, arrivals, inHouse, revenue, cancellations, housekeeping, audits] = await Promise.all([
        hotelPmsApi.occupancyReport(venueId, reportDate, reportDate),
        hotelPmsApi.arrivalsDeparturesReport(venueId, reportDate),
        hotelPmsApi.inHouseReport(venueId, reportDate),
        hotelPmsApi.revenueByChargeCodeReport(venueId, reportDate, reportDate),
        hotelPmsApi.cancellationReport(venueId, reportDate, reportDate),
        hotelPmsApi.housekeepingProductivityReport(venueId, reportDate, reportDate),
        hotelPmsApi.nightAudits(venueId, reportDate, reportDate),
      ]);
      const audit = audits.find(item => item.businessDate === reportDate && item.status === 'Closed') || audits[0] || null;
      const flash = audit?.status === 'Closed' ? await hotelPmsApi.flashReport(venueId, reportDate).catch(() => null) : null;
      setReportData({ occupancy, arrivals, inHouse, revenue, cancellations, housekeeping, audit, audits, flash });
    } catch (caught) {
      setError(caught instanceof Error ? caught.message : 'PMS reports could not be loaded.');
    }
  }, [canFinance, venueId, reportDate]);

  useEffect(() => { void load(); }, [load]);
  useEffect(() => { void refreshFolio(); }, [refreshFolio]);
  useEffect(() => {
    if (matchingReservationPaymentPartners.some(partner => partner.code === reservationCollectionForm.partnerCode)) return;
    const defaultPartner = matchingReservationPaymentPartners[0]?.code
      ?? (reservationCollectionForm.channel === 'card' && reservationPaymentOptions?.supportsHostedCardCheckout ? '__hosted__' : '');
    setReservationCollectionForm(current => ({ ...current, partnerCode: defaultPartner }));
  }, [matchingReservationPaymentPartners, reservationCollectionForm.channel, reservationCollectionForm.partnerCode, reservationPaymentOptions?.supportsHostedCardCheckout]);
  useEffect(() => {
    const attemptId = reservationPaymentResult?.paymentAttemptId;
    if (!attemptId || reservationPaymentResult.status?.toLowerCase() !== 'pending') return;
    const timer = window.setInterval(() => {
      void hotelPmsApi.refreshBookingPayment(attemptId)
        .then(result => {
          setReservationPaymentResult(current => current ? { ...current, status: result.status } : current);
          if (result.status.toLowerCase() !== 'pending') {
            setNotice(result.status.toLowerCase() === 'succeeded'
              ? 'Deposit received and hotel reservation confirmed.'
              : `Hotel deposit payment status: ${result.status}.`);
            void load();
          }
        })
        .catch(caught => setError(caught instanceof Error ? caught.message : 'Hotel deposit payment status could not be refreshed.'));
    }, 5000);
    return () => window.clearInterval(timer);
  }, [reservationPaymentResult?.paymentAttemptId, reservationPaymentResult?.status, load]);
  useEffect(() => {
    if (tab === 'reports')
      void loadReportData();
  }, [tab, loadReportData]);

  useEffect(() => {
    if (!canFrontDesk) return;
    let active = true;
    void hotelPmsApi.guests(guestSearch)
      .then(page => { if (active) setGuests(page.items); })
      .catch(caught => {
        if (active) setError(caught instanceof Error ? caught.message : 'Guest profiles could not be searched.');
      });
    return () => { active = false; };
  }, [canFrontDesk, guestSearch]);

  useEffect(() => {
    const guest = guests.find(item => item.id === profileGuestId);
    if (!guest) return;
    setProfileForm({
      preferencesJson: guest.preferencesJson || '{}',
      corporateAccountId: guest.corporateAccountId || '',
    });
  }, [guests, profileGuestId]);

  useEffect(() => {
    if (!canFrontDesk || !seasonalRateForm.ratePlanId) {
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
  }, [canFrontDesk, seasonalRateForm.ratePlanId]);

  const refreshAvailability = useCallback(async () => {
    if (!canFrontDesk || !venueId || !reservationForm.checkIn || !reservationForm.checkOut) return;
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
  }, [canFrontDesk, venueId, reservationForm.checkIn, reservationForm.checkOut, reservationForm.roomTypeId, reservationForm.adults, reservationForm.children, reservationForm.ratePlanId]);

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
      overbookingLimitPercent: Math.max(0, Math.min(100, Number(roomTypeForm.overbookingLimitPercent) || 0)),
    }), 'Room type created.');
    if (success) setRoomTypeForm({ name: '', baseRate: '', capacity: '2', amenities: '', overbookingLimitPercent: '0' });
  };

  const startEditRoomType = (type: HotelRoomTypeDto) => {
    setEditingRoomTypeId(type.id);
    setRoomTypeForm({
      name: type.name,
      baseRate: String(type.baseRate),
      capacity: String(type.capacity),
      amenities: displayStringList(type.amenitiesJson),
      overbookingLimitPercent: String(type.overbookingLimitPercent ?? 0),
    });
  };

  const saveRoomType = async () => {
    if (!editingRoomTypeId) return createRoomType();
    const current = roomTypes.find(type => type.id === editingRoomTypeId);
    if (!current) return;
    const success = await runAction(() => hotelPmsApi.updateRoomType(editingRoomTypeId, {
      name: roomTypeForm.name,
      baseRate: Number(roomTypeForm.baseRate),
      capacity: Number(roomTypeForm.capacity),
      isActive: current.isActive,
      amenities: roomTypeForm.amenities.split(',').map(value => value.trim()).filter(Boolean),
      overbookingLimitPercent: Math.max(0, Math.min(100, Number(roomTypeForm.overbookingLimitPercent) || 0)),
    }), 'Room type updated.');
    if (success) {
      setEditingRoomTypeId(null);
      setRoomTypeForm({ name: '', baseRate: '', capacity: '2', amenities: '', overbookingLimitPercent: '0' });
    }
  };

  const createRoom = async () => {
    if (!venueId || !roomForm.roomTypeId) return;
    const photoFile = roomForm.photoFile;
    setSaving(true);
    setError(null);
    setNotice(null);
    try {
      const created = await hotelPmsApi.createRoom({
        idempotencyKey: newIdempotencyKey(),
        venueId,
        roomTypeId: roomForm.roomTypeId,
        roomNumber: roomForm.roomNumber,
        floor: roomForm.floor || undefined,
        initialStatus: roomForm.initialStatus,
        features: roomForm.features.split(',').map(value => value.trim()).filter(Boolean),
      });
      setRoomForm(current => ({ ...current, roomNumber: '', floor: '', features: '', photoFile: null }));
      setNotice('Room created.');
      await load();
      if (photoFile) {
        try {
          await hotelPmsApi.uploadRoomPhoto(created.id, photoFile);
          await load();
          setNotice('Room created and photo uploaded.');
        } catch (photoError) {
          setError(`Room created, but photo upload failed: ${photoError instanceof Error ? photoError.message : 'Try uploading the photo again from the room list.'}`);
        }
      }
    } catch (caught) {
      setError(caught instanceof Error ? caught.message : 'The room could not be created.');
    } finally {
      setSaving(false);
    }
  };

  const uploadRoomPhoto = async (roomId: string, file: File) => {
    await runAction(() => hotelPmsApi.uploadRoomPhoto(roomId, file), 'Room photo updated.');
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

  const saveSeasonalRate = async () => {
    const payload = {
      roomTypeId: seasonalRateForm.roomTypeId,
      effectiveFrom: seasonalRateForm.effectiveFrom,
      effectiveTo: seasonalRateForm.effectiveTo,
      nightlyRate: Number(seasonalRateForm.nightlyRate),
      minimumNights: Number(seasonalRateForm.minimumNights),
    };
    const success = await runAction(
      () => editingSeasonalRateId
        ? hotelPmsApi.updateSeasonalRate(editingSeasonalRateId, payload)
        : hotelPmsApi.createSeasonalRate({ ratePlanId: seasonalRateForm.ratePlanId, ...payload }),
      editingSeasonalRateId ? 'Seasonal rate updated.' : 'Seasonal rate created.',
    );
    if (success) {
      setEditingSeasonalRateId(null);
      setSeasonalRateForm(current => ({ ...current, nightlyRate: '' }));
    }
  };

  const beginSeasonalRateEdit = (rate: HotelSeasonalRateDto) => {
    setEditingSeasonalRateId(rate.id);
    setSeasonalRateForm({
      ratePlanId: rate.ratePlanId,
      roomTypeId: rate.roomTypeId,
      effectiveFrom: rate.effectiveFrom,
      effectiveTo: rate.effectiveTo,
      nightlyRate: String(rate.nightlyRate),
      minimumNights: String(rate.minimumNights),
    });
  };

  const deleteSeasonalRate = async (rate: HotelSeasonalRateDto) => {
    if (!await confirmAction(`Delete seasonal rate for ${rate.roomTypeName} (${rate.effectiveFrom} – ${rate.effectiveTo})?`)) return;
    void runAction(() => hotelPmsApi.deleteSeasonalRate(rate.id), 'Seasonal rate deleted.').then(success => {
      if (success && editingSeasonalRateId === rate.id) {
        setEditingSeasonalRateId(null);
        setSeasonalRateForm(current => ({ ...current, nightlyRate: '' }));
      }
    });
  };

  const createFolioWindow = () => {
    if (!selectedFolioId || !folioWindowForm.name.trim()) return;
    void runFolioAction(
      () => hotelPmsApi.createFolioWindow(selectedFolioId, folioWindowForm.name.trim()),
      'Folio window created.',
    ).then(success => { if (success) setFolioWindowForm({ name: '' }); });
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
    const selectedRoom = availableRooms.find(room => room.roomId === reservationForm.roomId);
    const isOverbookSlot = selectedRoom?.isOverbookedSlot || reservationForm.roomId === '00000000-0000-0000-0000-000000000000';
    if (!venueId || !reservationForm.guestId || (!reservationForm.roomId && !reservationForm.roomTypeId)) return;
    if (!isOverbookSlot && !reservationForm.roomId) return;
    const depositAmount = selectedRoom?.depositRequiredAmount ?? 0;
    const hostedCard = reservationCollectionForm.channel === 'card'
      && reservationPaymentOptions?.supportsHostedCardCheckout === true
      && reservationCollectionForm.partnerCode === '__hosted__';
    if (depositAmount > 0 && (!reservationCollectionForm.partnerCode
      || reservationPaymentOptionsLoading || reservationPaymentOptionsError
      || reservationCollectionForm.channel === 'mobile_money' && !reservationCollectionForm.accountNumber.trim()
      || reservationCollectionForm.channel === 'card' && !hostedCard && !reservationCollectionForm.accountNumber.trim()
      || hostedCard && !reservationCollectionForm.email.trim())) {
      setError('Enter the required payment details to collect the room deposit.');
      return;
    }
    const collection = depositAmount > 0 ? {
      channel: reservationCollectionForm.channel,
      partnerCode: reservationCollectionForm.partnerCode === '__hosted__' ? undefined : reservationCollectionForm.partnerCode,
      accountNumber: hostedCard ? undefined : reservationCollectionForm.accountNumber.trim(),
      accountName: reservationCollectionForm.accountName.trim() || undefined,
      email: reservationCollectionForm.email.trim() || undefined,
      expiryDateMonth: Number(reservationCollectionForm.expiryDateMonth) || 0,
      expiryDateYear: Number(reservationCollectionForm.expiryDateYear) || 0,
      cvv: reservationCollectionForm.cvv || undefined,
    } : undefined;
    setSaving(true);
    setError(null);
    setNotice(null);
    try {
      const paymentResult = await hotelPmsApi.createReservation({
        idempotencyKey: newIdempotencyKey(),
        venueId,
        guestId: reservationForm.guestId,
        roomId: isOverbookSlot ? undefined : reservationForm.roomId,
        roomTypeId: isOverbookSlot ? (selectedRoom?.roomTypeId || reservationForm.roomTypeId || undefined) : (reservationForm.roomTypeId || undefined),
        checkIn: reservationForm.checkIn,
        checkOut: reservationForm.checkOut,
        adults: Number(reservationForm.adults),
        children: Number(reservationForm.children),
        ratePlanId: reservationForm.ratePlanId || undefined,
        reservationGroupId: reservationForm.reservationGroupId || undefined,
        collection,
      });
      setReservationPaymentResult(paymentResult.paymentAttemptId ? paymentResult : null);
      setReservationCollectionForm(current => ({ ...current, accountNumber: '', cvv: '' }));
      setNotice(paymentResult.paymentAttemptId
        ? paymentResult.status.toLowerCase() === 'pending'
          ? 'Reservation created. Waiting for the payment provider to confirm the deposit.'
          : paymentResult.status.toLowerCase() === 'succeeded'
            ? 'Deposit received and hotel reservation confirmed.'
            : `Hotel deposit payment status: ${paymentResult.status}.`
        : isOverbookSlot ? 'Overbooked reservation created (unassigned). Assign a room before check-in.' : 'Reservation created.');
      setReservationForm(current => ({ ...current, roomId: '' }));
      setAvailableRooms([]);
      await load();
    } catch (caught) {
      setError(caught instanceof Error ? caught.message : 'The hotel reservation could not be created.');
    } finally {
      setSaving(false);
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
    const isAssign = !reservation.roomId;
    void runAction(() => hotelPmsApi.moveReservationRoom(reservation.id, moveRoomId), isAssign ? 'Room assigned to overbooked reservation.' : 'Guest moved to the selected room.');
  };

  const collectReservationDeposit = (reservation: HotelReservationDto) => {
    const remaining = (reservation.depositRequiredAmount || 0) - (reservation.depositCollectedAmount || 0);
    if (remaining <= 0 || !depositCollectionForm.assetAccountId || !depositCollectionForm.depositLiabilityChargeCodeId)
      return;
    void runAction(() => hotelPmsApi.collectDeposit(reservation.id, {
      idempotencyKey: newIdempotencyKey(),
      amount: remaining,
      assetAccountId: depositCollectionForm.assetAccountId,
      depositLiabilityChargeCodeId: depositCollectionForm.depositLiabilityChargeCodeId,
      paymentMethod: depositCollectionForm.paymentMethod,
    }), 'Deposit collected and posted to the guest-deposit liability account.');
  };

  const saveDepositAccountingMapping = async () => {
    if (!venueId || !depositCollectionForm.assetAccountId
      || !depositCollectionForm.depositLiabilityChargeCodeId)
      return;
    setSaving(true);
    setError(null);
    setNotice(null);
    try {
      const mapping = await hotelPmsApi.saveDepositAccountingMapping({
        venueId,
        assetAccountId: depositCollectionForm.assetAccountId,
        depositLiabilityChargeCodeId: depositCollectionForm.depositLiabilityChargeCodeId,
      });
      setDepositAccountingSetup(current => ({
        venueId,
        mapping,
        suggestedAssetAccountId: current?.suggestedAssetAccountId ?? null,
      }));
      setNotice('Provider booking deposits will post to the selected clearing and guest-liability accounts.');
    } catch (caught) {
      setError(caught instanceof Error ? caught.message : 'Hotel deposit accounting could not be saved.');
    } finally {
      setSaving(false);
    }
  };

  const runFolioAction = async (action: () => Promise<unknown>, successMessage: string) => {
    const success = await runAction(action, successMessage);
    if (success) await refreshFolio();
    return success;
  };

  const collectFolioPayment = () => {
    if (!selectedFolioId || !folioPaymentForm.folioWindowId || !folioAssetAccountId) return;
    void runFolioAction(() => hotelPmsApi.collectFolioPayment(selectedFolioId, {
      folioWindowId: folioPaymentForm.folioWindowId,
      idempotencyKey: newIdempotencyKey(),
      amount: Number(folioPaymentForm.amount),
      assetAccountId: folioAssetAccountId,
      paymentMethod: folioPaymentForm.paymentMethod,
    }), 'Folio payment posted to Finance.');
  };

  const applyGuestDeposit = () => {
    if (!selectedFolioId || !depositApplicationForm.paymentId) return;
    void runFolioAction(() => hotelPmsApi.applyDeposit(selectedFolioId, {
      paymentId: depositApplicationForm.paymentId,
      idempotencyKey: newIdempotencyKey(),
      amount: Number(depositApplicationForm.amount),
    }), 'Guest deposit applied against the hotel receivable.');
  };

  const refundFolioPayment = () => {
    if (!refundForm.paymentId || !folioAssetAccountId) return;
    void runFolioAction(() => hotelPmsApi.refundFolioPayment(refundForm.paymentId, {
      idempotencyKey: newIdempotencyKey(),
      amount: Number(refundForm.amount),
      assetAccountId: folioAssetAccountId,
      reason: refundForm.reason,
    }), 'Refund posted to Finance.');
  };

  const requestFolioAdjustment = () => {
    if (!selectedFolioId) return;
    const isAdjustment = adjustmentForm.actionType === 'Adjustment';
    void runFolioAction(() => hotelPmsApi.requestFolioAdjustment(selectedFolioId, {
      actionType: adjustmentForm.actionType,
      folioWindowId: isAdjustment ? adjustmentForm.folioWindowId : undefined,
      chargeCodeId: isAdjustment ? adjustmentForm.chargeCodeId : undefined,
      chargeId: isAdjustment ? undefined : adjustmentForm.chargeId,
      idempotencyKey: newIdempotencyKey(),
      amount: isAdjustment ? Number(adjustmentForm.amount) : 0,
      description: adjustmentForm.description,
      reason: adjustmentForm.reason,
    }), `${isAdjustment ? 'Adjustment' : 'Void'} submitted for independent approval.`);
  };

  const decideFolioAdjustment = (requestId: string, approve: boolean) => {
    void runFolioAction(
      () => hotelPmsApi.decideFolioAdjustment(
        requestId, approve, adjustmentDecisionReason || undefined,
      ),
      approve ? 'Folio adjustment approved and posted.' : 'Folio adjustment rejected.',
    );
  };

  const postFolioCharge = () => {
    if (!selectedFolioId || !postChargeForm.description.trim() || Number(postChargeForm.amount) <= 0) return;
    void runFolioAction(() => hotelPmsApi.postFolioCharge(selectedFolioId, {
      folioWindowId: postChargeForm.folioWindowId || undefined,
      chargeCodeId: postChargeForm.chargeCodeId || undefined,
      idempotencyKey: newIdempotencyKey(),
      description: postChargeForm.description.trim(),
      amount: Number(postChargeForm.amount),
      businessDate: postChargeForm.businessDate || undefined,
      adjustmentReason: postChargeForm.adjustmentReason.trim() || undefined,
    }), 'Folio charge posted.').then(success => {
      if (success) setPostChargeForm(current => ({ ...current, amount: '', description: '', adjustmentReason: '' }));
    });
  };

  const transferFolioCharge = (chargeId: string) => {
    const form = transferChargeForm[chargeId];
    if (!form?.toWindowId || !form.reason.trim()) return;
    void runFolioAction(() => hotelPmsApi.transferFolioCharge(chargeId, {
      toWindowId: form.toWindowId,
      idempotencyKey: newIdempotencyKey(),
      reason: form.reason.trim(),
    }), 'Folio charge transferred.').then(success => {
      if (success) setTransferChargeForm(current => ({ ...current, [chargeId]: { toWindowId: '', reason: '' } }));
    });
  };

  const settleFolioToCityLedger = () => {
    if (!selectedFolioId) return;
    void runFolioAction(() => hotelPmsApi.settleFolioToCityLedger(selectedFolioId, {
      idempotencyKey: newIdempotencyKey(),
      dueDate: cityLedgerDueDate || undefined,
    }), 'Folio transferred to the corporate Finance AR ledger.');
  };

  const closeFolio = () => {
    if (!selectedFolioId) return;
    void runFolioAction(
      () => hotelPmsApi.closeFolio(selectedFolioId, newIdempotencyKey()),
      'Folio closed after settlement.',
    );
  };

  const closeNightAudit = async () => {
    if (!venueId || !reportDate) return;
    const success = await runAction(
      () => hotelPmsApi.closeNightAudit(venueId, reportDate, newIdempotencyKey()),
      `Night audit closed for ${reportDate}.`,
    );
    if (success) await loadReportData();
  };

  const createCorporateAccount = async () => {
    const success = await runAction(() => hotelPmsApi.createCorporateAccount({
      ...corporateAccountForm,
      billingEmail: corporateAccountForm.billingEmail || undefined,
      customerId: corporateAccountForm.customerId || undefined,
    }), 'Corporate account created.');
    if (success) setCorporateAccountForm({ code: '', name: '', billingEmail: '', customerId: '' });
  };

  const setCorporateFinanceCustomer = (accountId: string) => {
    void runAction(
      () => hotelPmsApi.setCorporateFinanceCustomer(
        accountId, corporateCustomerSelections[accountId] || undefined,
      ),
      'Corporate Finance customer mapping saved.',
    );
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
  const tabDescriptions: Record<HotelTab, string> = {
    reservations: 'Find availability, book stays, and manage arrivals and departures.',
    rooms: 'Manage room types, room inventory, and room readiness.',
    housekeeping: 'Review room-turn work and move each task through inspection.',
    setup: 'Configure rate plans, seasonal pricing, charge codes, and policies.',
    folios: 'Review guest charges, payments, deposits, approvals, and settlement.',
    reports: 'Track occupancy, revenue, arrivals, departures, and night audit.',
  };
  const activeTab = visibleTabs.find(item => item.id === tab) ?? tabs[0]!;
  const onTabKeyDown = (event: React.KeyboardEvent<HTMLButtonElement>, index: number) => {
    const nextIndex = event.key === 'ArrowRight' ? (index + 1) % visibleTabs.length
      : event.key === 'ArrowLeft' ? (index - 1 + visibleTabs.length) % visibleTabs.length
        : event.key === 'Home' ? 0 : event.key === 'End' ? visibleTabs.length - 1 : -1;
    if (nextIndex < 0) return;
    event.preventDefault();
    const nextTab = visibleTabs[nextIndex];
    if (!nextTab) return;
    setTab(nextTab.id);
    document.getElementById(`hotel-tab-${nextTab.id}`)?.focus();
  };
  const chargeAccountOptions = glAccounts.filter(account => (
    chargeCodeForm.category === 'Tax' || chargeCodeForm.category === 'DepositLiability'
      ? account.accountType === 'Liability'
      : account.accountType === 'Revenue'
  ));
  const ruleChargeCodeOptions = chargeCodes.filter(code =>
    code.category === (chargeRuleForm.ruleType === 'Tax' ? 'Tax' : 'ServiceCharge'));
  const depositAccountingMapping = depositAccountingSetup?.mapping ?? null;
  const mappedDepositAsset = glAccounts.find(account =>
    account.id === depositAccountingMapping?.assetAccountId);
  const mappedDepositLiability = chargeCodes.find(code =>
    code.id === depositAccountingMapping?.depositLiabilityChargeCodeId);

  return (
    <div className="mx-auto w-full max-w-[1600px] space-y-5 sm:space-y-6">
      <section className="card flex flex-col gap-4 border-slate-200/80 bg-linear-to-br from-white to-slate-50 sm:flex-row sm:items-center sm:justify-between">
        <div className="min-w-0">
          <p className="text-xs font-semibold uppercase tracking-[0.14em] text-brand-700">Property operations</p>
          <h2 className="mt-1 text-2xl font-bold tracking-tight text-gray-900 sm:text-3xl">Hotel PMS</h2>
          <p className="mt-1 max-w-2xl text-sm text-gray-500">Manage reservations, rooms, guest accounts, folios, and daily operations in one workspace.</p>
        </div>
        <div className="w-full shrink-0 sm:w-72">
          <label className="mb-1.5 block text-xs font-semibold uppercase tracking-wide text-gray-500">Property</label>
          <VenueSelector value={venueId} onChange={setVenueId} />
          {selectedVenue && (
            <p className="mt-1 text-right text-xs text-gray-500">
              Property time zone {venueTimeZone} · Check-in {selectedVenue.hotelCheckInTime?.slice(0, 5) ?? '15:00'} · Check-out {selectedVenue.hotelCheckOutTime?.slice(0, 5) ?? '11:00'}
            </p>
          )}
        </div>
      </section>

      {propertyError && (
        <p role="alert" className="rounded-lg border border-red-200 bg-red-50 p-3 text-sm text-red-700">
          Property time settings could not be loaded: {propertyError}
        </p>
      )}
      {error && (
        <div role="alert" className="flex items-start justify-between gap-3 rounded-lg border border-red-200 bg-red-50 p-3">
          <div className="min-w-0">
            <p className="text-sm font-medium text-red-800">Error</p>
            <p className="mt-0.5 whitespace-pre-wrap wrap-break-word text-sm text-red-700">{error}</p>
          </div>
          <button type="button" onClick={() => setError(null)} className="shrink-0 rounded-sm px-2 py-1 text-xs font-medium text-red-700 hover:bg-red-100" aria-label="Dismiss error">Dismiss</button>
        </div>
      )}
      {notice && (
        <div role="status" className="flex items-start justify-between gap-3 rounded-lg border border-green-200 bg-green-50 p-3">
          <p className="min-w-0 whitespace-pre-wrap wrap-break-word text-sm text-green-700">{notice}</p>
          <button type="button" onClick={() => setNotice(null)} className="shrink-0 rounded-sm px-2 py-1 text-xs font-medium text-green-700 hover:bg-green-100" aria-label="Dismiss message">Dismiss</button>
        </div>
      )}
      {reservationPaymentResult?.paymentAttemptId && (
        <section role="status" className="space-y-3 rounded-lg border border-blue-200 bg-blue-50 p-4 text-sm text-blue-900">
          <div className="flex flex-wrap justify-between gap-2">
            <p className="font-semibold">Room deposit payment: {reservationPaymentResult.status}</p>
            <p>{reservationPaymentResult.currency} {reservationPaymentResult.depositAmount.toFixed(2)}</p>
          </div>
          <p>{reservationPaymentResult.status.toLowerCase() === 'pending'
            ? 'The room is held while the provider confirms payment.'
            : reservationPaymentResult.status.toLowerCase() === 'succeeded'
              ? 'Deposit confirmed and the reservation is secured.'
              : 'Payment was not completed. Review the reservation before trying again.'}</p>
          {reservationPaymentResult.clientSecret && <a href={reservationPaymentResult.clientSecret} target="_blank" rel="noreferrer" className="inline-flex font-medium underline underline-offset-2">Continue to secure provider checkout</a>}
          {reservationPaymentResult.redirectHtml && <iframe title="Secure payment verification" sandbox="allow-forms allow-scripts allow-top-navigation-by-user-activation" srcDoc={reservationPaymentResult.redirectHtml} className="h-72 w-full rounded-md border bg-white" />}
        </section>
      )}

      {venueId && !loading && <section className="grid grid-cols-2 gap-3 sm:grid-cols-4 sm:gap-4" aria-label="Property snapshot">
        {[
          { label: 'Rooms', value: String(rooms.length), note: 'in inventory', icon: BedDouble },
          { label: 'Occupied', value: String(rooms.filter(room => room.status === 'Occupied').length), note: 'rooms in use', icon: CalendarCheck },
          { label: 'Open stays', value: String(reservations.filter(item => ['Reserved', 'CheckedIn'].includes(item.status)).length), note: 'upcoming or in house', icon: ReceiptText },
          { label: 'Housekeeping', value: String(tasks.filter(task => !['Inspected', 'Cancelled'].includes(task.status)).length), note: 'open tasks', icon: ClipboardCheck },
        ].map(({ label, value, note, icon: Icon }) => (
          <div key={label} className="card flex min-w-0 items-center gap-3 p-4 sm:p-5">
            <span className="flex h-10 w-10 shrink-0 items-center justify-center rounded-xl bg-brand-50 text-brand-700"><Icon size={18} /></span>
            <div className="min-w-0"><p className="truncate text-xs font-semibold uppercase tracking-wide text-gray-500">{label}</p><p className="mt-0.5 text-xl font-bold leading-tight text-gray-900">{value}</p><p className="truncate text-xs text-gray-500">{note}</p></div>
          </div>
        ))}
      </section>}

      <div className="flex min-w-0 flex-col gap-3 sm:flex-row sm:items-center sm:justify-between">
        <div className="workspace-tabs min-w-0 flex-1" role="tablist" aria-label="Hotel PMS sections">
          {visibleTabs.map(({ id, label, icon: Icon }, index) => (
            <button key={id} id={`hotel-tab-${id}`} role="tab" aria-selected={tab === id} aria-controls={`hotel-tabpanel-${id}`} tabIndex={tab === id ? 0 : -1}
              className="workspace-tab" onClick={() => setTab(id)} onKeyDown={event => onTabKeyDown(event, index)}>
              <Icon size={16} aria-hidden="true" /> {label}
            </button>
          ))}
        </div>
        <button
          className="btn-secondary min-h-11 shrink-0 px-3 sm:mr-0.5"
          onClick={() => void load()}
          disabled={loading}
        >
          <RefreshCw size={15} className={loading ? 'animate-spin' : ''} /> Refresh
        </button>
      </div>

      <div className="card flex min-w-0 flex-col gap-1 border-l-4 border-l-brand-500 py-4 sm:flex-row sm:items-center sm:justify-between">
        <div className="min-w-0"><h3 className="text-lg font-semibold text-gray-900">{activeTab.label}</h3><p className="mt-0.5 text-sm text-gray-500">{tabDescriptions[activeTab.id]}</p></div>
        <p className="shrink-0 text-xs font-medium text-gray-500">{loading ? 'Updating property data…' : venueId ? 'Live property workspace' : 'Select a property to begin'}</p>
      </div>

      {loading && <LoadingSpinner message="Loading hotel operations..." />}

      {!loading && tab === 'rooms' && (
        <div role="tabpanel" id="hotel-tabpanel-rooms" aria-labelledby="hotel-tab-rooms" tabIndex={0} className="grid min-w-0 gap-5 xl:grid-cols-2">
          <section className="card space-y-4">
            <h3 className="font-semibold text-gray-900">Room types</h3>
            {isManager && <div className="grid gap-3 sm:grid-cols-2">
              <HotelField label="Room type name"><input className={inputClass} value={roomTypeForm.name} onChange={event => setRoomTypeForm({ ...roomTypeForm, name: event.target.value })} /></HotelField>
              <HotelField label="Nightly base rate"><input className={inputClass} type="number" min="0" step="0.01" value={roomTypeForm.baseRate} onChange={event => setRoomTypeForm({ ...roomTypeForm, baseRate: event.target.value })} /></HotelField>
              <HotelField label="Guest capacity"><input className={inputClass} type="number" min="1" value={roomTypeForm.capacity} onChange={event => setRoomTypeForm({ ...roomTypeForm, capacity: event.target.value })} /></HotelField>
              <HotelField label="Overbooking limit (%)"><input className={inputClass} type="number" min="0" max="100" value={roomTypeForm.overbookingLimitPercent} onChange={event => setRoomTypeForm({ ...roomTypeForm, overbookingLimitPercent: event.target.value })} /></HotelField>
              <HotelField label="Amenities, separated by commas" className="sm:col-span-2"><input className={inputClass} value={roomTypeForm.amenities} onChange={event => setRoomTypeForm({ ...roomTypeForm, amenities: event.target.value })} /></HotelField>
              <div className="flex gap-2 sm:col-span-2">
                <button className="btn-primary flex items-center gap-2" onClick={() => void saveRoomType()} disabled={saving || !roomTypeForm.name.trim() || roomTypeForm.baseRate === ''}>
                  <Plus size={16} /> {editingRoomTypeId ? 'Save room type' : 'Add room type'}
                </button>
                {editingRoomTypeId && <button className="btn-secondary" onClick={() => { setEditingRoomTypeId(null); setRoomTypeForm({ name: '', baseRate: '', capacity: '2', amenities: '', overbookingLimitPercent: '0' }); }}>Cancel</button>}
              </div>
            </div>}
            <div className="divide-y divide-gray-100">
              {roomTypes.map(type => (
                <div key={type.id} className="flex justify-between gap-3 py-3 text-sm">
                  <span>
                    {type.name} · sleeps {type.capacity}
                    {(type.overbookingLimitPercent ?? 0) > 0 && <span className="ml-2 rounded-sm bg-amber-100 px-2 py-0.5 text-xs text-amber-800">Overbook {type.overbookingLimitPercent}%</span>}
                    {type.amenitiesJson !== '[]' && (
                      <span className="block text-xs text-gray-500">{displayStringList(type.amenitiesJson)}</span>
                    )}
                  </span>
                  <span className="flex items-center gap-3">
                    <span className="font-medium">{type.currencyCode} {type.baseRate.toFixed(2)}</span>
                    {isManager && <button className="text-brand-700 hover:underline" onClick={() => startEditRoomType(type)}>Edit</button>}
                  </span>
                </div>
              ))}
              {roomTypes.length === 0 && <EmptyState title="No room types yet" description="Create a room type to configure capacity and nightly rate." />}
            </div>
          </section>

          <section className="card space-y-4">
            <h3 className="font-semibold text-gray-900">Rooms</h3>
            {isManager && <div className="grid gap-3 sm:grid-cols-2">
              <HotelField label="Room type"><select className={inputClass} value={roomForm.roomTypeId} onChange={event => setRoomForm({ ...roomForm, roomTypeId: event.target.value })}>
                <option value="">Select room type</option>
                {roomTypes.map(type => <option key={type.id} value={type.id}>{type.name}</option>)}
              </select></HotelField>
              <HotelField label="Room number"><input className={inputClass} value={roomForm.roomNumber} onChange={event => setRoomForm({ ...roomForm, roomNumber: event.target.value })} /></HotelField>
              <HotelField label="Floor, optional"><input className={inputClass} value={roomForm.floor} onChange={event => setRoomForm({ ...roomForm, floor: event.target.value })} /></HotelField>
              <HotelField label="Room features, separated by commas"><input className={inputClass} value={roomForm.features} onChange={event => setRoomForm({ ...roomForm, features: event.target.value })} /></HotelField>
              <HotelField label="Room photo"><input className={inputClass} type="file" accept="image/jpeg,image/png,image/webp,image/gif" onChange={event => setRoomForm({ ...roomForm, photoFile: event.target.files?.[0] ?? null })} />{roomForm.photoFile && <span className="block text-xs text-gray-500">{roomForm.photoFile.name}</span>}</HotelField>
              <HotelField label="Initial room status"><select className={inputClass} value={roomForm.initialStatus} onChange={event => setRoomForm({ ...roomForm, initialStatus: event.target.value })}>
                <option value="VacantDirty">Vacant dirty</option>
                <option value="VacantClean">Vacant clean</option>
                <option value="OutOfService">Out of service</option>
              </select></HotelField>
              <button className="btn-primary flex items-center gap-2 sm:col-span-2" onClick={() => void createRoom()} disabled={saving || !roomForm.roomTypeId || !roomForm.roomNumber.trim()}>
                <Plus size={16} /> Add room
              </button>
            </div>}
            <div className="overflow-x-auto">
              <table className="w-full text-left text-sm">
                <thead><tr className="border-b text-xs uppercase text-gray-500"><th className="py-2">Room</th><th>Type</th><th>Status</th>{isManager && <th>Photo</th>}{canHousekeep && <th>Set status</th>}</tr></thead>
                <tbody className="divide-y divide-gray-100">
                  {rooms.map(room => (
                    <tr key={room.id}>
                      <td className="py-3 font-medium">{room.roomNumber}</td><td>{room.roomTypeName}</td><td>{room.status}</td>
                      {isManager && <td className="py-2">
                        <div className="flex items-center gap-2">
                          {room.photoUrl && <img src={room.photoUrl} alt={`${room.roomNumber} room`} className="h-10 w-14 rounded object-cover" />}
                          <label className="cursor-pointer text-xs font-medium text-brand-700 hover:underline">
                            {room.photoUrl ? 'Replace' : 'Upload'}
                            <input type="file" accept="image/jpeg,image/png,image/webp,image/gif" className="sr-only" disabled={saving} onChange={event => {
                              const file = event.target.files?.[0];
                              if (file) void uploadRoomPhoto(room.id, file);
                              event.target.value = '';
                            }} />
                          </label>
                        </div>
                      </td>}
                      {canHousekeep && <td>
                        {room.status !== 'Occupied' && (
                          <select className="input-field py-1" value={room.status} onChange={event => setRoomStatus(room, event.target.value)}>
                            {['VacantDirty', 'VacantClean', 'OutOfService'].map(status => <option key={status} value={status}>{status}</option>)}
                          </select>
                        )}
                      </td>}
                    </tr>
                  ))}
                  {rooms.length === 0 && <tr><td colSpan={3 + (isManager ? 1 : 0) + (canHousekeep ? 1 : 0)}><EmptyState title="No rooms configured" description={isManager ? 'Add rooms for this venue.' : 'No rooms are configured for this venue.'} /></td></tr>}
                </tbody>
              </table>
            </div>
          </section>
        </div>
      )}

      {!loading && tab === 'setup' && (
        <div role="tabpanel" id="hotel-tabpanel-setup" aria-labelledby="hotel-tab-setup" tabIndex={0} className="min-w-0 space-y-5">
          <section className="card space-y-4">
            <div>
              <h3 className="font-semibold text-gray-900">Rate plans and effective-dated rates</h3>
              <p className="mt-1 text-sm text-gray-500">A seasonal rate must cover every night in a quoted stay.</p>
            </div>
            <div className="grid gap-3 sm:grid-cols-2 xl:grid-cols-4">
              <HotelField label="Plan code"><input className={inputClass} value={ratePlanForm.code} onChange={event => setRatePlanForm({ ...ratePlanForm, code: event.target.value })} /></HotelField>
              <HotelField label="Plan name"><input className={inputClass} value={ratePlanForm.name} onChange={event => setRatePlanForm({ ...ratePlanForm, name: event.target.value })} /></HotelField>
              <HotelField label="Effective from"><input className={inputClass} type="date" value={ratePlanForm.effectiveFrom} onChange={event => setRatePlanForm({ ...ratePlanForm, effectiveFrom: event.target.value })} /></HotelField>
              <HotelField label="Effective to, optional"><input className={inputClass} type="date" value={ratePlanForm.effectiveTo} onChange={event => setRatePlanForm({ ...ratePlanForm, effectiveTo: event.target.value })} /></HotelField>
              <button className="btn-primary md:col-span-2" onClick={() => void createRatePlan()} disabled={
                saving || !venueId || !ratePlanForm.code.trim() || !ratePlanForm.name.trim() ||
                (['Fixed', 'PercentageOfStay'].includes(ratePlanForm.cancellationFeeType) && !ratePlanForm.cancellationFeeAmount) ||
                (['Fixed', 'PercentageOfStay'].includes(ratePlanForm.noShowFeeType) && !ratePlanForm.noShowFeeAmount) ||
                Boolean(ratePlanForm.depositAmount && Number(ratePlanForm.depositAmount) <= 0)
              }>Add rate plan</button>
            </div>
            <div className="grid gap-3 rounded-lg border border-gray-100 p-3 md:grid-cols-3">
              <h4 className="font-medium md:col-span-3">Cancellation and no-show policy</h4>
              <HotelField label="Free cancellation days"><input className={inputClass} type="number" min="0" max="365" value={ratePlanForm.freeCancellationDays} onChange={event => setRatePlanForm({ ...ratePlanForm, freeCancellationDays: event.target.value })} /></HotelField>
              <HotelField label="Cancellation fee"><select className={inputClass} value={ratePlanForm.cancellationFeeType} onChange={event => setRatePlanForm({ ...ratePlanForm, cancellationFeeType: event.target.value })}>
                <option value="">No cancellation fee</option><option value="Fixed">Fixed amount</option>
                <option value="FirstNight">First night</option><option value="FullStay">Full stay</option>
                <option value="PercentageOfStay">Percentage of stay</option>
              </select></HotelField>
              {['Fixed', 'PercentageOfStay'].includes(ratePlanForm.cancellationFeeType) && (
                <HotelField label={ratePlanForm.cancellationFeeType === 'Fixed' ? 'Cancellation fee amount' : 'Cancellation fee percent'}><input className={inputClass} type="number" min="0.01" step="0.01" value={ratePlanForm.cancellationFeeAmount} onChange={event => setRatePlanForm({ ...ratePlanForm, cancellationFeeAmount: event.target.value })} /></HotelField>
              )}
              <HotelField label="No-show fee"><select className={inputClass} value={ratePlanForm.noShowFeeType} onChange={event => setRatePlanForm({ ...ratePlanForm, noShowFeeType: event.target.value })}>
                <option value="">No no-show fee</option><option value="Fixed">Fixed amount</option>
                <option value="FirstNight">First night</option><option value="FullStay">Full stay</option>
                <option value="PercentageOfStay">Percentage of stay</option>
              </select></HotelField>
              {['Fixed', 'PercentageOfStay'].includes(ratePlanForm.noShowFeeType) && (
                <HotelField label={ratePlanForm.noShowFeeType === 'Fixed' ? 'No-show fee amount' : 'No-show fee percent'}><input className={inputClass} type="number" min="0.01" step="0.01" value={ratePlanForm.noShowFeeAmount} onChange={event => setRatePlanForm({ ...ratePlanForm, noShowFeeAmount: event.target.value })} /></HotelField>
              )}
              <p className="text-xs text-gray-500 md:col-span-3">Fees are configured per plan, evaluated in the venue time zone, and posted to Finance when assessed.</p>
            </div>
            <div className="grid gap-3 rounded-lg border border-gray-100 p-3 md:grid-cols-4">
              <h4 className="font-medium md:col-span-4">Reservation deposit requirement</h4>
              <HotelField label="Deposit calculation"><select className={inputClass} value={ratePlanForm.depositCalculationType} onChange={event => setRatePlanForm({ ...ratePlanForm, depositCalculationType: event.target.value })}>
                <option value="Fixed">Fixed amount</option><option value="PercentageOfStay">Percentage of stay</option>
              </select></HotelField>
              <HotelField label={ratePlanForm.depositCalculationType === 'Fixed' ? 'Deposit amount' : 'Deposit percent'}><input className={inputClass} type="number" min="0.01" step="0.01" value={ratePlanForm.depositAmount} onChange={event => setRatePlanForm({ ...ratePlanForm, depositAmount: event.target.value })} /></HotelField>
              <HotelField label="Deposit collection timing"><select className={inputClass} value={ratePlanForm.depositCollectionTiming} onChange={event => setRatePlanForm({ ...ratePlanForm, depositCollectionTiming: event.target.value })}>
                <option value="AtBooking">Due at booking</option><option value="DaysBeforeCheckIn">Due before check-in</option>
                <option value="AtCheckIn">Due at check-in</option>
              </select></HotelField>
              {ratePlanForm.depositCollectionTiming === 'DaysBeforeCheckIn' && (
                <HotelField label="Days before check-in"><input className={inputClass} type="number" min="0" max="365" value={ratePlanForm.depositDueDaysBeforeCheckIn} onChange={event => setRatePlanForm({ ...ratePlanForm, depositDueDaysBeforeCheckIn: event.target.value })} /></HotelField>
              )}
              <p className="text-xs text-gray-500 md:col-span-4">Leave the amount blank for no deposit. Collect a due deposit from the reservation list; it posts to a liability account until earned.</p>
            </div>
            <div className="grid gap-3 rounded-lg border border-gray-100 p-3 sm:grid-cols-2 xl:grid-cols-3">
              <HotelField label="Rate plan"><select className={inputClass} value={seasonalRateForm.ratePlanId} disabled={!!editingSeasonalRateId} onChange={event => setSeasonalRateForm({ ...seasonalRateForm, ratePlanId: event.target.value })}>
                <option value="">Select rate plan</option>
                {ratePlans.map(plan => <option key={plan.id} value={plan.id}>{plan.code} · {plan.name}</option>)}
              </select></HotelField>
              <HotelField label="Room type"><select className={inputClass} value={seasonalRateForm.roomTypeId} onChange={event => setSeasonalRateForm({ ...seasonalRateForm, roomTypeId: event.target.value })}>
                <option value="">Select room type</option>
                {roomTypes.map(type => <option key={type.id} value={type.id}>{type.name}</option>)}
              </select></HotelField>
              <HotelField label="Nightly rate"><input className={inputClass} type="number" min="0" step="0.01" value={seasonalRateForm.nightlyRate} onChange={event => setSeasonalRateForm({ ...seasonalRateForm, nightlyRate: event.target.value })} /></HotelField>
              <HotelField label="Effective from"><input className={inputClass} type="date" value={seasonalRateForm.effectiveFrom} onChange={event => setSeasonalRateForm({ ...seasonalRateForm, effectiveFrom: event.target.value })} /></HotelField>
              <HotelField label="Effective through"><input className={inputClass} type="date" value={seasonalRateForm.effectiveTo} onChange={event => setSeasonalRateForm({ ...seasonalRateForm, effectiveTo: event.target.value })} /></HotelField>
              <HotelField label="Minimum nights"><input className={inputClass} type="number" min="1" value={seasonalRateForm.minimumNights} onChange={event => setSeasonalRateForm({ ...seasonalRateForm, minimumNights: event.target.value })} /></HotelField>
              <div className="md:col-span-3 flex gap-2">
                <button className="btn-primary" onClick={() => void saveSeasonalRate()} disabled={saving || !seasonalRateForm.ratePlanId || !seasonalRateForm.roomTypeId || !seasonalRateForm.nightlyRate}>{editingSeasonalRateId ? 'Save seasonal rate' : 'Add seasonal rate'}</button>
                {editingSeasonalRateId && <button className="btn-secondary" onClick={() => { setEditingSeasonalRateId(null); setSeasonalRateForm(current => ({ ...current, nightlyRate: '' })); }} disabled={saving}>Cancel edit</button>}
              </div>
            </div>
            <div className="overflow-x-auto">
              <table className="w-full text-left text-sm">
                <thead><tr className="border-b text-xs uppercase text-gray-500"><th className="py-2">Room type</th><th>Effective dates</th><th>Rate/night</th><th>Minimum stay</th><th>Actions</th></tr></thead>
                <tbody className="divide-y divide-gray-100">
                  {seasonalRates.map(rate => (
                    <tr key={rate.id}>
                      <td className="py-2">{rate.roomTypeName}</td>
                      <td>{rate.effectiveFrom} – {rate.effectiveTo}</td>
                      <td>{rate.currencyCode} {rate.nightlyRate.toFixed(2)}</td>
                      <td>{rate.minimumNights} nights</td>
                      <td className="space-x-2 whitespace-nowrap">
                        <button className="text-brand-700 hover:underline" onClick={() => beginSeasonalRateEdit(rate)} disabled={saving}>Edit</button>
                        <button className="text-red-700 hover:underline" onClick={() => deleteSeasonalRate(rate)} disabled={saving}>Delete</button>
                      </td>
                    </tr>
                  ))}
                  {seasonalRates.length === 0 && <tr><td className="py-3 text-gray-500" colSpan={5}>No seasonal rates for the selected plan.</td></tr>}
                </tbody>
              </table>
            </div>
          </section>

          <section className="card space-y-4">
            <div>
              <h3 className="font-semibold text-gray-900">Charge codes and ledger mapping</h3>
              <p className="mt-1 text-sm text-gray-500">Only active ledger accounts of the required revenue or liability type are available.</p>
            </div>
            <div className="grid gap-3 sm:grid-cols-2 xl:grid-cols-3">
              <HotelField label="Charge code"><input className={inputClass} value={chargeCodeForm.code} onChange={event => setChargeCodeForm({ ...chargeCodeForm, code: event.target.value })} /></HotelField>
              <HotelField label="Description"><input className={inputClass} value={chargeCodeForm.name} onChange={event => setChargeCodeForm({ ...chargeCodeForm, name: event.target.value })} /></HotelField>
              <HotelField label="Category"><select className={inputClass} value={chargeCodeForm.category} onChange={event => setChargeCodeForm({ ...chargeCodeForm, category: event.target.value })}>
                <option value="RoomRevenue">Room revenue</option><option value="OtherRevenue">Other revenue</option>
                <option value="ServiceCharge">Service charge</option><option value="Tax">Tax liability</option>
                <option value="DepositLiability">Deposit liability</option>
              </select></HotelField>
              <HotelField label="General ledger account"><select className={inputClass} value={chargeCodeForm.glAccountId} onChange={event => setChargeCodeForm({ ...chargeCodeForm, glAccountId: event.target.value })}>
                <option value="">Select GL account</option>
                {chargeAccountOptions.map(account => <option key={account.id} value={account.id}>{account.code} · {account.name}</option>)}
              </select></HotelField>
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
            <div className="grid gap-3 sm:grid-cols-2 xl:grid-cols-3">
              <HotelField label="Charge code"><select className={inputClass} value={chargeRuleForm.chargeCodeId} onChange={event => setChargeRuleForm({ ...chargeRuleForm, chargeCodeId: event.target.value })}>
                <option value="">Select charge code</option>
                {ruleChargeCodeOptions.map(code => <option key={code.id} value={code.id}>{code.code} · {code.name}</option>)}
              </select></HotelField>
              <HotelField label="Rule type"><select className={inputClass} value={chargeRuleForm.ruleType} onChange={event => {
                const ruleType = event.target.value as 'Tax' | 'ServiceCharge';
                const compatibleCode = chargeCodes.find(code => code.category === (ruleType === 'Tax' ? 'Tax' : 'ServiceCharge'));
                setChargeRuleForm(current => ({
                  ...current, ruleType, chargeCodeId: compatibleCode?.id || '',
                }));
              }}>
                <option value="Tax">Tax</option><option value="ServiceCharge">Service charge</option>
              </select></HotelField>
              <HotelField label="Calculation method"><select className={inputClass} value={chargeRuleForm.calculationType} onChange={event => setChargeRuleForm({ ...chargeRuleForm, calculationType: event.target.value as 'Percentage' | 'FixedPerNight' })}>
                <option value="Percentage">Percentage</option><option value="FixedPerNight">Fixed per night</option>
              </select></HotelField>
              <HotelField label="Calculation basis"><select className={inputClass} value={chargeRuleForm.calculationBasis} onChange={event => setChargeRuleForm({ ...chargeRuleForm, calculationBasis: event.target.value as 'RoomRevenue' | 'PrecedingCharges' })}>
                <option value="RoomRevenue">Room revenue</option><option value="PrecedingCharges">Preceding charges</option>
              </select></HotelField>
              <HotelField label={chargeRuleForm.calculationType === 'Percentage' ? 'Rate (%)' : 'Amount per night'}><input className={inputClass} type="number" min="0" step="0.01" value={chargeRuleForm.rate} onChange={event => setChargeRuleForm({ ...chargeRuleForm, rate: event.target.value })} /></HotelField>
              <HotelField label="Calculation order"><input className={inputClass} type="number" min="1" value={chargeRuleForm.sequence} onChange={event => setChargeRuleForm({ ...chargeRuleForm, sequence: event.target.value })} /></HotelField>
              <HotelField label="Effective from"><input className={inputClass} type="date" value={chargeRuleForm.effectiveFrom} onChange={event => setChargeRuleForm({ ...chargeRuleForm, effectiveFrom: event.target.value })} /></HotelField>
              <HotelField label="Effective to, optional"><input className={inputClass} type="date" value={chargeRuleForm.effectiveTo} onChange={event => setChargeRuleForm({ ...chargeRuleForm, effectiveTo: event.target.value })} /></HotelField>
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
        <div role="tabpanel" id="hotel-tabpanel-reservations" aria-labelledby="hotel-tab-reservations" tabIndex={0} className="min-w-0 space-y-5">
          <section className="card space-y-4">
            <h3 className="font-semibold text-gray-900">Book a room</h3>
            <div className="grid gap-3 sm:grid-cols-2 xl:grid-cols-4">
              <HotelField label="Guest"><select className={inputClass} value={reservationForm.guestId} onChange={event => setReservationForm({ ...reservationForm, guestId: event.target.value })}>
                <option value="">Select guest</option>
                {guests.map(guest => <option key={guest.id} value={guest.id}>{guest.firstName} {guest.lastName}</option>)}
              </select></HotelField>
              <HotelField label="Room type"><select className={inputClass} value={reservationForm.roomTypeId} onChange={event => setReservationForm({ ...reservationForm, roomTypeId: event.target.value })}>
                <option value="">Any room type</option>
                {roomTypes.map(type => <option key={type.id} value={type.id}>{type.name}</option>)}
              </select></HotelField>
              <HotelField label="Rate plan"><select className={inputClass} value={reservationForm.ratePlanId} onChange={event => setReservationForm({ ...reservationForm, ratePlanId: event.target.value })}>
                <option value="">Base room rate</option>
                {ratePlans.map(plan => <option key={plan.id} value={plan.id}>{plan.code} · {plan.name}</option>)}
              </select></HotelField>
              <HotelField label="Reservation group"><select className={inputClass} value={reservationForm.reservationGroupId} onChange={event => setReservationForm({ ...reservationForm, reservationGroupId: event.target.value })}>
                <option value="">Individual booking</option>
                {reservationGroups.map(group => <option key={group.id} value={group.id}>{group.code} · {group.name}</option>)}
              </select></HotelField>
              <HotelField label="Check-in"><input className={inputClass} type="date" value={reservationForm.checkIn} onChange={event => setReservationForm({ ...reservationForm, checkIn: event.target.value })} /></HotelField>
              <HotelField label="Check-out"><input className={inputClass} type="date" value={reservationForm.checkOut} onChange={event => setReservationForm({ ...reservationForm, checkOut: event.target.value })} /></HotelField>
              <HotelField label="Adults"><input className={inputClass} type="number" min="1" value={reservationForm.adults} onChange={event => setReservationForm({ ...reservationForm, adults: event.target.value })} /></HotelField>
              <HotelField label="Children"><input className={inputClass} type="number" min="0" value={reservationForm.children} onChange={event => setReservationForm({ ...reservationForm, children: event.target.value })} /></HotelField>
              <HotelField label="Available room" className="sm:col-span-2 xl:col-span-3"><select className={inputClass} value={reservationForm.roomId} onChange={event => setReservationForm({ ...reservationForm, roomId: event.target.value })}>
                <option value="">Select available room</option>
                {availableRooms.map(room => <option key={`${room.roomId}-${room.roomTypeId || room.roomNumber}`} value={room.roomId}>
                  {room.isOverbookedSlot ? `Overbook (unassigned) · ${room.roomTypeName}` : `${room.roomNumber} · ${room.roomTypeName}`} · {room.currencyCode} {room.nightlyRate.toFixed(2)}/night
                  {room.stayTotal != null ? ` · stay ${room.currencyCode} ${room.stayTotal.toFixed(2)}` : ''} · capacity {room.capacity}
                  {room.isOverbookedSlot ? ` · ${room.overbookedCount ?? 0}/${room.overbookingLimit ?? 0} overbooked` : ''}
                </option>)}
              </select></HotelField>
              {availableRooms.find(room => room.roomId === reservationForm.roomId)?.photoUrl && (
                <img
                  src={availableRooms.find(room => room.roomId === reservationForm.roomId)?.photoUrl ?? ''}
                  alt="Selected room"
                  className="h-32 w-full rounded-lg object-cover sm:col-span-2 xl:col-span-3"
                />
              )}
              {selectedReservationRoom && (selectedReservationRoom.depositRequiredAmount ?? 0) > 0 && (
                <div className="space-y-3 rounded-lg border border-amber-200 bg-amber-50/60 p-4 sm:col-span-2 xl:col-span-4">
                  <div>
                    <h4 className="font-semibold text-gray-900">Collect booking deposit</h4>
                    <p className="mt-1 text-sm text-gray-700">
                      Due now: {selectedReservationRoom.currencyCode} {(selectedReservationRoom.depositRequiredAmount ?? 0).toFixed(2)}
                      {selectedReservationRoom.depositDueDate ? ` by ${new Date(selectedReservationRoom.depositDueDate).toLocaleDateString()}` : ''}
                    </p>
                    <p className="mt-1 text-xs text-gray-600">The reservation is held while the tenant&apos;s provider confirms payment.</p>
                  </div>
                  {reservationPaymentOptionsLoading && <p role="status" className="text-sm text-gray-600">Loading tenant payment providers…</p>}
                  {reservationPaymentOptionsError && <p role="alert" className="text-sm text-red-700">{reservationPaymentOptionsError}</p>}
                  {reservationPaymentOptions && (
                    <>
                      <div className="grid gap-3 sm:grid-cols-2">
                        <HotelField label="Payment method">
                          <select className={inputClass} value={reservationCollectionForm.channel} onChange={event => setReservationCollectionForm({
                            ...reservationCollectionForm, channel: event.target.value as 'mobile_money' | 'card', partnerCode: '',
                          })}>
                            <option value="mobile_money">Mobile money</option><option value="card">Card</option>
                          </select>
                        </HotelField>
                        <HotelField label="Payment provider">
                          <select className={inputClass} value={reservationCollectionForm.partnerCode} onChange={event => setReservationCollectionForm({
                            ...reservationCollectionForm, partnerCode: event.target.value,
                          })}>
                            <option value="">Choose provider</option>
                            {matchingReservationPaymentPartners.map(partner => <option key={partner.code} value={partner.code}>{partner.name || partner.code}</option>)}
                            {reservationCollectionForm.channel === 'card' && reservationPaymentOptions.supportsHostedCardCheckout
                              && <option value="__hosted__">Secure hosted card checkout</option>}
                          </select>
                        </HotelField>
                      </div>
                      {reservationCollectionForm.channel === 'mobile_money' ? (
                        <div className="grid gap-3 sm:grid-cols-2">
                          <HotelField label="Payer mobile number">
                            <input className={inputClass} autoComplete="tel" value={reservationCollectionForm.accountNumber}
                              onChange={event => setReservationCollectionForm({ ...reservationCollectionForm, accountNumber: event.target.value })} />
                          </HotelField>
                          <HotelField label="Account holder name">
                            <input className={inputClass} value={reservationCollectionForm.accountName}
                              onChange={event => setReservationCollectionForm({ ...reservationCollectionForm, accountName: event.target.value })} />
                          </HotelField>
                        </div>
                      ) : reservationCollectionForm.partnerCode === '__hosted__' ? (
                        <HotelField label="Email for secure checkout">
                          <input className={inputClass} type="email" autoComplete="email" value={reservationCollectionForm.email}
                            onChange={event => setReservationCollectionForm({ ...reservationCollectionForm, email: event.target.value })} />
                        </HotelField>
                      ) : (
                        <div className="grid gap-3 sm:grid-cols-2">
                          <HotelField label="Cardholder name">
                            <input className={inputClass} autoComplete="cc-name" value={reservationCollectionForm.accountName}
                              onChange={event => setReservationCollectionForm({ ...reservationCollectionForm, accountName: event.target.value })} />
                          </HotelField>
                          <HotelField label="Email">
                            <input className={inputClass} type="email" autoComplete="email" value={reservationCollectionForm.email}
                              onChange={event => setReservationCollectionForm({ ...reservationCollectionForm, email: event.target.value })} />
                          </HotelField>
                          <HotelField label="Card number">
                            <input className={inputClass} inputMode="numeric" autoComplete="cc-number" value={reservationCollectionForm.accountNumber}
                              onChange={event => setReservationCollectionForm({ ...reservationCollectionForm, accountNumber: event.target.value })} />
                          </HotelField>
                          <div className="grid grid-cols-3 gap-2">
                            <HotelField label="Month"><input className={inputClass} inputMode="numeric" autoComplete="cc-exp-month" value={reservationCollectionForm.expiryDateMonth} onChange={event => setReservationCollectionForm({ ...reservationCollectionForm, expiryDateMonth: event.target.value })} /></HotelField>
                            <HotelField label="Year"><input className={inputClass} inputMode="numeric" autoComplete="cc-exp-year" value={reservationCollectionForm.expiryDateYear} onChange={event => setReservationCollectionForm({ ...reservationCollectionForm, expiryDateYear: event.target.value })} /></HotelField>
                            <HotelField label="CVV"><input className={inputClass} inputMode="numeric" autoComplete="cc-csc" value={reservationCollectionForm.cvv} onChange={event => setReservationCollectionForm({ ...reservationCollectionForm, cvv: event.target.value })} /></HotelField>
                          </div>
                        </div>
                      )}
                    </>
                  )}
                  {!reservationPaymentOptionsLoading && reservationPaymentOptions && matchingReservationPaymentPartners.length === 0
                    && !(reservationCollectionForm.channel === 'card' && reservationPaymentOptions.supportsHostedCardCheckout)
                    && <p role="alert" className="text-sm text-red-700">No provider supports this payment method.</p>}
                </div>
              )}
              <button className="btn-primary flex items-center justify-center gap-2" onClick={() => void createReservation()}
                disabled={saving || !reservationForm.guestId || !reservationForm.roomId ||
                  !!reservationPaymentResult?.paymentAttemptId && reservationPaymentResult.status.toLowerCase() === 'pending' ||
                  !!selectedReservationRoom?.depositRequiredAmount && (
                    reservationPaymentOptionsLoading || !!reservationPaymentOptionsError || !reservationCollectionForm.partnerCode ||
                    reservationCollectionForm.channel === 'mobile_money' && !reservationCollectionForm.accountNumber.trim() ||
                    reservationCollectionForm.channel === 'card' && reservationCollectionForm.partnerCode !== '__hosted__' && !reservationCollectionForm.accountNumber.trim() ||
                    reservationCollectionForm.partnerCode === '__hosted__' && !reservationCollectionForm.email.trim()
                  )}>
                <CalendarCheck size={16} /> {selectedReservationRoom?.depositRequiredAmount
                  ? 'Collect deposit & create reservation'
                  : selectedReservationRoom?.isOverbookedSlot ? 'Create overbook reservation' : 'Create reservation'}
              </button>
            </div>
            <details className="rounded-lg border border-gray-200 p-3">
              <summary className="cursor-pointer text-sm font-medium">Create a new guest profile</summary>
              <div className="mt-3 grid gap-3 sm:grid-cols-2 xl:grid-cols-5">
                <HotelField label="First name"><input className={inputClass} value={guestForm.firstName} onChange={event => setGuestForm({ ...guestForm, firstName: event.target.value })} /></HotelField>
                <HotelField label="Last name"><input className={inputClass} value={guestForm.lastName} onChange={event => setGuestForm({ ...guestForm, lastName: event.target.value })} /></HotelField>
                <HotelField label="Email"><input className={inputClass} type="email" value={guestForm.email} onChange={event => setGuestForm({ ...guestForm, email: event.target.value })} /></HotelField>
                <HotelField label="Phone"><input className={inputClass} value={guestForm.phone} onChange={event => setGuestForm({ ...guestForm, phone: event.target.value })} /></HotelField>
                <button className="btn-primary" onClick={() => void createGuest()} disabled={saving || !guestForm.firstName.trim() || !guestForm.lastName.trim()}>Add guest</button>
              </div>
            </details>
          </section>

          <section className="card space-y-4">
            <div>
              <h3 className="font-semibold text-gray-900">Guest profiles</h3>
              <p className="mt-1 text-sm text-gray-500">Search guests, maintain non-sensitive preference data, and link corporate accounts.</p>
            </div>
            <HotelField label="Find a guest"><input className={inputClass} placeholder="Search name, email, or phone" value={guestSearch} onChange={event => setGuestSearch(event.target.value)} /></HotelField>
            <div className="grid gap-3 md:grid-cols-2">
              <HotelField label="Guest profile"><select className={inputClass} value={profileGuestId} onChange={event => setProfileGuestId(event.target.value)}>
                <option value="">Select guest profile</option>
                {guests.map(guest => <option key={guest.id} value={guest.id}>{guest.firstName} {guest.lastName}{guest.email ? ` · ${guest.email}` : ''}</option>)}
              </select></HotelField>
              <HotelField label="Corporate account"><select className={inputClass} value={profileForm.corporateAccountId} onChange={event => setProfileForm({ ...profileForm, corporateAccountId: event.target.value })}>
                <option value="">No corporate account</option>
                {corporateAccounts.map(account => <option key={account.id} value={account.id}>{account.code} · {account.name}</option>)}
              </select></HotelField>
              <HotelField label="Guest preferences (JSON)" className="md:col-span-2"><textarea
                className={`${inputClass} min-h-24 md:col-span-2`}
                value={profileForm.preferencesJson}
                onChange={event => setProfileForm({ ...profileForm, preferencesJson: event.target.value })}
              /></HotelField>
              <button className="btn-primary md:col-span-2" onClick={() => void saveGuestProfile()} disabled={saving || !profileGuestId}>Save guest profile</button>
            </div>
            {isManager && <details className="rounded-lg border border-gray-200 p-3">
              <summary className="cursor-pointer text-sm font-medium">Add corporate account</summary>
              <div className="mt-3 grid gap-3 md:grid-cols-3">
                <HotelField label="Account code"><input className={inputClass} value={corporateAccountForm.code} onChange={event => setCorporateAccountForm({ ...corporateAccountForm, code: event.target.value })} /></HotelField>
                <HotelField label="Company name"><input className={inputClass} value={corporateAccountForm.name} onChange={event => setCorporateAccountForm({ ...corporateAccountForm, name: event.target.value })} /></HotelField>
                <HotelField label="Billing email, optional"><input className={inputClass} type="email" value={corporateAccountForm.billingEmail} onChange={event => setCorporateAccountForm({ ...corporateAccountForm, billingEmail: event.target.value })} /></HotelField>
                <HotelField label="Finance customer"><select className={inputClass} value={corporateAccountForm.customerId} onChange={event => setCorporateAccountForm({ ...corporateAccountForm, customerId: event.target.value })}>
                  <option value="">Link Finance customer later</option>
                  {customers.map(customer => <option key={customer.id} value={customer.id}>{customer.firstName} {customer.lastName}{customer.email ? ` · ${customer.email}` : ''}</option>)}
                </select></HotelField>
                <button className="btn-primary md:col-span-2" onClick={() => void createCorporateAccount()} disabled={saving || !corporateAccountForm.code.trim() || !corporateAccountForm.name.trim()}>Add corporate account</button>
              </div>
              <div className="mt-4 space-y-2 border-t border-gray-100 pt-3">
                {isManager && <p className="text-sm font-medium text-gray-700">Finance customer mappings</p>}
                {corporateAccounts.map(account => (
                  <div key={account.id} className="grid gap-2 sm:grid-cols-[minmax(0,1fr)_minmax(0,2fr)_auto] sm:items-center">
                    <span className="text-sm">{account.code} · {account.name}</span>
                    {isManager && <select className={inputClass} aria-label={`Finance customer for ${account.name}`} value={corporateCustomerSelections[account.id] || ''} onChange={event => setCorporateCustomerSelections(current => ({ ...current, [account.id]: event.target.value }))}>
                      <option value="">No Finance customer</option>
                      {customers.map(customer => <option key={customer.id} value={customer.id}>{customer.firstName} {customer.lastName}{customer.email ? ` · ${customer.email}` : ''}</option>)}
                    </select>}
                    {isManager && <button className="text-sm text-brand-700 hover:underline" onClick={() => setCorporateFinanceCustomer(account.id)} disabled={saving}>Save mapping</button>}
                  </div>
                ))}
                {corporateAccounts.length === 0 && <p className="text-xs text-gray-500">Create a corporate account to enable city-ledger billing.</p>}
              </div>
            </details>}
            <details className="rounded-lg border border-gray-200 p-3">
              <summary className="cursor-pointer text-sm font-medium">Create reservation group</summary>
              <div className="mt-3 grid gap-3 md:grid-cols-4">
                <HotelField label="Group code"><input className={inputClass} value={reservationGroupForm.code} onChange={event => setReservationGroupForm({ ...reservationGroupForm, code: event.target.value })} /></HotelField>
                <HotelField label="Group name"><input className={inputClass} value={reservationGroupForm.name} onChange={event => setReservationGroupForm({ ...reservationGroupForm, name: event.target.value })} /></HotelField>
                <HotelField label="Group organizer"><select className={inputClass} value={reservationGroupForm.organizerGuestId} onChange={event => setReservationGroupForm({ ...reservationGroupForm, organizerGuestId: event.target.value })}>
                  <option value="">No organizer profile</option>
                  {guests.map(guest => <option key={guest.id} value={guest.id}>{guest.firstName} {guest.lastName}</option>)}
                </select></HotelField>
                <button className="btn-primary" onClick={() => void createReservationGroup()} disabled={saving || !reservationGroupForm.code.trim() || !reservationGroupForm.name.trim()}>Add group</button>
              </div>
            </details>
            {isManager && <details className="rounded-lg border border-gray-200 p-3">
              <summary className="cursor-pointer text-sm font-medium">Merge duplicate profiles</summary>
              <p className="mt-2 text-xs text-gray-500">The target survives; reservations move to it. Conflicting corporate links or preference values must be resolved first.</p>
              <div className="mt-3 grid gap-3 md:grid-cols-3">
                <HotelField label="Duplicate profile"><select className={inputClass} value={mergeForm.sourceGuestId} onChange={event => setMergeForm({ ...mergeForm, sourceGuestId: event.target.value })}>
                  <option value="">Duplicate profile to merge</option>
                  {guests.map(guest => <option key={guest.id} value={guest.id}>{guest.firstName} {guest.lastName}{guest.email ? ` · ${guest.email}` : ''}</option>)}
                </select></HotelField>
                <HotelField label="Surviving profile"><select className={inputClass} value={mergeForm.targetGuestId} onChange={event => setMergeForm({ ...mergeForm, targetGuestId: event.target.value })}>
                  <option value="">Surviving profile</option>
                  {guests.map(guest => <option key={guest.id} value={guest.id}>{guest.firstName} {guest.lastName}{guest.email ? ` · ${guest.email}` : ''}</option>)}
                </select></HotelField>
                <button className="btn-secondary" onClick={() => void mergeGuestProfiles()} disabled={saving || !mergeForm.sourceGuestId || !mergeForm.targetGuestId || mergeForm.sourceGuestId === mergeForm.targetGuestId}>Merge profiles</button>
              </div>
            </details>}
          </section>

          <section className="card">
            <div className="mb-4 flex flex-wrap items-start justify-between gap-4">
              <div>
                <h3 className="font-semibold text-gray-900">Reservations</h3>
                <p className="mt-1 text-sm text-gray-500">Deposits post to a liability account until earned.</p>
              </div>
              <div className="grid w-full gap-2 sm:grid-cols-2 xl:max-w-4xl xl:grid-cols-4">
                <select
                  className={inputClass}
                  aria-label="Hotel deposit clearing asset account"
                  value={depositCollectionForm.assetAccountId}
                  onChange={event => setDepositCollectionForm({ ...depositCollectionForm, assetAccountId: event.target.value })}
                >
                  <option value="">Select clearing asset</option>
                  {glAccounts.filter(account => account.accountType === 'Asset' && account.normalBalance === 'Debit')
                    .filter(account => account.venueId === null || account.venueId === venueId)
                    .map(account => <option key={account.id} value={account.id}>{account.code} · {account.name}</option>)}
                </select>
                <select
                  className={inputClass}
                  aria-label="Hotel deposit liability charge code"
                  value={depositCollectionForm.depositLiabilityChargeCodeId}
                  onChange={event => setDepositCollectionForm({ ...depositCollectionForm, depositLiabilityChargeCodeId: event.target.value })}
                >
                  <option value="">Select deposit liability</option>
                  {chargeCodes.filter(code => code.isActive && code.category === 'DepositLiability')
                    .map(code => <option key={code.id} value={code.id}>{code.code} · {code.name}</option>)}
                </select>
                <select
                  className={inputClass}
                  aria-label="Deposit payment method"
                  value={depositCollectionForm.paymentMethod}
                  onChange={event => setDepositCollectionForm({ ...depositCollectionForm, paymentMethod: event.target.value })}
                >
                  <option value="Card">Card</option><option value="Cash">Cash</option>
                  <option value="BankTransfer">Bank transfer</option><option value="Other">Other</option>
                </select>
                {isManager && (
                  <button
                    className="btn-secondary"
                    onClick={() => void saveDepositAccountingMapping()}
                    disabled={saving || !venueId || !depositCollectionForm.assetAccountId
                      || !depositCollectionForm.depositLiabilityChargeCodeId}
                  >
                    {depositAccountingMapping ? 'Update provider accounts' : 'Save provider accounts'}
                  </button>
                )}
              </div>
            </div>
            <p className="mb-4 text-sm text-gray-500" role="status">
              {depositAccountingMapping
                ? `Provider booking deposits post to ${mappedDepositAsset
                  ? `${mappedDepositAsset.code} · ${mappedDepositAsset.name}` : 'the saved clearing asset'}`
                  + ` and ${mappedDepositLiability
                    ? `${mappedDepositLiability.code} · ${mappedDepositLiability.name}` : 'the saved guest-deposit liability'}.`
                : 'Save the clearing asset and a DepositLiability charge code above before accepting provider-paid hotel booking deposits. Create the charge code in Property setup if needed.'}
            </p>
            <div className="overflow-x-auto">
              <table className="w-full text-left text-sm">
                <thead><tr className="border-b text-xs uppercase text-gray-500"><th className="py-2">Guest</th><th>Room</th><th>Stay</th><th>Group</th><th>Status</th><th>Rate/night</th><th>Actions</th></tr></thead>
                <tbody className="divide-y divide-gray-100">
                  {reservations.map(reservation => (
                    <tr key={reservation.id}>
                      <td className="py-3">{reservation.guestFirstName} {reservation.guestLastName}</td>
                      <td>
                        {reservation.roomNumber || <span className="rounded-sm bg-amber-100 px-2 py-0.5 text-xs text-amber-800">Unassigned{reservation.roomTypeName ? ` · ${reservation.roomTypeName}` : ' (overbook)'}</span>}
                      </td>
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
                        {(reservation.depositRequiredAmount || 0) > (reservation.depositCollectedAmount || 0) &&
                          ['Reserved', 'CheckedIn'].includes(reservation.status) && (
                            <button
                              className="text-brand-700 hover:underline"
                              onClick={() => collectReservationDeposit(reservation)}
                              disabled={saving || !depositCollectionForm.assetAccountId || !depositCollectionForm.depositLiabilityChargeCodeId}
                            >
                              Collect deposit
                            </button>
                          )}
                        {reservation.status === 'Reserved' && <>
                          <button className="text-brand-700 hover:underline" onClick={() => beginReservationEdit(reservation)} disabled={saving}>Edit</button>
                          {!reservation.roomId && (
                            <>
                              <select
                                className="input-field py-1"
                                aria-label={`Assign room for reservation ${reservation.id}`}
                                value={moveRoomId}
                                onChange={event => setMoveRoomId(event.target.value)}
                              >
                                <option value="">Assign room…</option>
                                {rooms.filter(room =>
                                  room.status === 'VacantClean' &&
                                  (!reservation.roomTypeId || room.roomTypeId === reservation.roomTypeId))
                                  .map(room => <option key={room.id} value={room.id}>{room.roomNumber}</option>)}
                              </select>
                              <button className="text-brand-700 hover:underline" onClick={() => moveReservationRoom(reservation)} disabled={saving || !moveRoomId}>Assign</button>
                            </>
                          )}
                          <button className="text-brand-700 hover:underline" onClick={() => changeReservation(reservation, 'checkIn')} disabled={saving || !reservation.roomId} title={!reservation.roomId ? 'Assign a room before check-in' : undefined}>Check in</button>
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
                              room.roomTypeId === (reservation.roomTypeId || rooms.find(current => current.id === reservation.roomId)?.roomTypeId))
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
                <HotelField label="Check-in"><input className={inputClass} type="date" value={reservationEditForm.checkIn} onChange={event => setReservationEditForm({ ...reservationEditForm, checkIn: event.target.value })} /></HotelField>
                <HotelField label="Check-out"><input className={inputClass} type="date" value={reservationEditForm.checkOut} onChange={event => setReservationEditForm({ ...reservationEditForm, checkOut: event.target.value })} /></HotelField>
                <HotelField label="Rate plan"><select className={inputClass} value={reservationEditForm.ratePlanId} onChange={event => setReservationEditForm({ ...reservationEditForm, ratePlanId: event.target.value })}>
                  <option value="">Base room rate</option>
                  {ratePlans.map(plan => <option key={plan.id} value={plan.id}>{plan.code} · {plan.name}</option>)}
                </select></HotelField>
                <HotelField label="Adults"><input className={inputClass} type="number" min="1" value={reservationEditForm.adults} onChange={event => setReservationEditForm({ ...reservationEditForm, adults: event.target.value })} /></HotelField>
                <HotelField label="Children"><input className={inputClass} type="number" min="0" value={reservationEditForm.children} onChange={event => setReservationEditForm({ ...reservationEditForm, children: event.target.value })} /></HotelField>
                <button className="btn-primary" onClick={() => void saveReservationEdit()} disabled={saving}>Save reservation changes</button>
              </div>
            </section>
          )}
        </div>
      )}

      {!loading && tab === 'housekeeping' && (
        <section role="tabpanel" id="hotel-tabpanel-housekeeping" aria-labelledby="hotel-tab-housekeeping" tabIndex={0} className="card space-y-4">
          <div className="flex flex-wrap items-center justify-between gap-3">
            <div>
              <h3 className="font-semibold text-gray-900">Housekeeping tasks</h3>
              <p className="mt-1 text-sm text-gray-500">Checked-out stays open a room-turn task automatically.</p>
            </div>
            {isManager && <div className="grid w-full gap-3 sm:w-auto sm:grid-cols-[minmax(9rem,1fr)_minmax(8rem,auto)_auto] sm:items-end">
              <HotelField label="Room"><select className="input-field w-full" value={taskForm.roomId} onChange={event => setTaskForm({ ...taskForm, roomId: event.target.value })}>
                <option value="">Select room</option>
                {rooms.filter(room => room.status !== 'Occupied' && room.status !== 'OutOfService').map(room => <option key={room.id} value={room.id}>{room.roomNumber}</option>)}
              </select></HotelField>
              <HotelField label="Priority"><select className="input-field w-full" value={taskForm.priority} onChange={event => setTaskForm({ ...taskForm, priority: event.target.value })}>
                {['Low', 'Normal', 'High'].map(priority => <option key={priority}>{priority}</option>)}
              </select></HotelField>
              <button className="btn-primary flex min-h-11 items-center gap-2" onClick={() => void createHousekeepingTask()} disabled={saving || !taskForm.roomId}><Plus size={16} /> Add task</button>
            </div>}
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

      {!loading && tab === 'folios' && (
        <div role="tabpanel" id="hotel-tabpanel-folios" aria-labelledby="hotel-tab-folios" tabIndex={0} className="min-w-0 space-y-5">
          <section className="card grid gap-4 md:grid-cols-[minmax(0,1fr)_auto] md:items-end">
            <div>
              <h3 className="font-semibold text-gray-900">Guest folio</h3>
              <p className="mt-1 text-sm text-gray-500">Charges and payments post through Finance. Deposits remain liabilities until applied or refunded.</p>
            </div>
            <HotelField label="Reservation folio" className="w-full md:w-80"><select
              className={inputClass}
              value={selectedFolioId}
              onChange={event => setSelectedFolioId(event.target.value)}
            >
              <option value="">Select a reservation folio</option>
              {reservations.map(reservation => {
                if (!reservation.folioId) return null;
                return (
                  <option key={reservation.folioId} value={reservation.folioId}>
                    {reservation.guestFirstName} {reservation.guestLastName} · Room {reservation.roomNumber || 'unassigned'} · {reservation.status}
                  </option>
                );
              })}
            </select></HotelField>
          </section>

          {folioDetails && (
            <>
              <section className="card flex flex-wrap items-center justify-between gap-4">
                <div>
                  <p className="text-sm text-gray-500">Folio status</p>
                  <p className="font-semibold text-gray-900">{folioDetails.folio.status}</p>
                </div>
                <div>
                  <p className="text-sm text-gray-500">Outstanding balance</p>
                  <p className="text-xl font-bold text-gray-900">
                    {folioDetails.folio.currencyCode} {folioDetails.folio.balance.toFixed(2)}
                  </p>
                </div>
                {folioDetails.settlement && (
                  <div className="text-sm">
                    <p className="text-gray-500">Settlement</p>
                    <p className="font-medium">{folioDetails.settlement.settlementType}
                      {folioDetails.settlement.arInvoiceId ? ` · AR ${folioDetails.settlement.arInvoiceId}` : ''}
                    </p>
                  </div>
                )}
              </section>

              <section className="card space-y-3">
                <div className="flex flex-wrap items-center justify-between gap-3">
                  <div>
                    <h3 className="font-semibold text-gray-900">Folio windows</h3>
                    <p className="text-sm text-gray-500">Split charges/payments across named windows for guest or corporate billing.</p>
                  </div>
                  {folioDetails.folio.status === 'Open' && (
                    <div className="flex gap-2">
                      <HotelField label="New window name" className="flex-1"><input className={inputClass} value={folioWindowForm.name} onChange={event => setFolioWindowForm({ name: event.target.value })} /></HotelField>
                      <button className="btn-secondary" onClick={createFolioWindow} disabled={saving || !folioWindowForm.name.trim()}>Add window</button>
                    </div>
                  )}
                </div>
                <div className="flex flex-wrap gap-2">
                  {folioWindows.map(window => (
                    <span key={window.id} className="rounded-full bg-gray-100 px-3 py-1 text-xs text-gray-700">
                      {window.name} · #{window.windowNumber} · {window.status} · {folioDetails.folio.currencyCode} {window.balance.toFixed(2)}
                    </span>
                  ))}
                  {folioWindows.length === 0 && <p className="text-sm text-gray-500">No folio windows.</p>}
                </div>
              </section>

              <section className="card space-y-3">
                <h3 className="font-semibold text-gray-900">Charges</h3>
                {folioDetails.folio.status === 'Open' && (
                  <div className="grid gap-3 rounded-lg border border-gray-100 p-3 md:grid-cols-3">
                    <h4 className="font-medium md:col-span-3">Post charge</h4>
                    <HotelField label="Folio window"><select className={inputClass} value={postChargeForm.folioWindowId} onChange={event => setPostChargeForm({ ...postChargeForm, folioWindowId: event.target.value })}>
                      <option value="">Window (optional/default)</option>
                      {folioWindows.filter(window => window.status === 'Open').map(window => <option key={window.id} value={window.id}>{window.name}</option>)}
                    </select></HotelField>
                    <HotelField label="Charge code"><select className={inputClass} value={postChargeForm.chargeCodeId} onChange={event => setPostChargeForm({ ...postChargeForm, chargeCodeId: event.target.value })}>
                      <option value="">Charge code (optional)</option>
                      {chargeCodes.filter(code => code.isActive).map(code => <option key={code.id} value={code.id}>{code.code} · {code.name}</option>)}
                    </select></HotelField>
                    <HotelField label="Business date"><input className={inputClass} type="date" value={postChargeForm.businessDate} onChange={event => setPostChargeForm({ ...postChargeForm, businessDate: event.target.value })} /></HotelField>
                    <HotelField label="Charge description"><input className={inputClass} value={postChargeForm.description} onChange={event => setPostChargeForm({ ...postChargeForm, description: event.target.value })} /></HotelField>
                    <HotelField label="Amount"><input className={inputClass} type="number" min="0.01" step="0.01" value={postChargeForm.amount} onChange={event => setPostChargeForm({ ...postChargeForm, amount: event.target.value })} /></HotelField>
                    <HotelField label="Adjustment reason, optional"><input className={inputClass} value={postChargeForm.adjustmentReason} onChange={event => setPostChargeForm({ ...postChargeForm, adjustmentReason: event.target.value })} /></HotelField>
                    <div className="md:col-span-3">
                      <button className="btn-secondary" onClick={postFolioCharge} disabled={saving || !postChargeForm.description.trim() || Number(postChargeForm.amount) <= 0}>Post charge</button>
                    </div>
                  </div>
                )}
                <div className="overflow-x-auto">
                  <table className="w-full text-left text-sm">
                    <thead><tr className="border-b text-xs uppercase text-gray-500"><th className="py-2">Date</th><th>Description</th><th>Type</th><th>Amount</th><th>Status</th><th>Action</th></tr></thead>
                    <tbody className="divide-y divide-gray-100">
                      {folioDetails.charges.map(charge => (
                        <tr key={charge.id}>
                          <td className="py-2">{charge.businessDate || '—'}</td>
                          <td>{charge.description}{charge.adjustmentReason ? <span className="block text-xs text-gray-500">{charge.adjustmentReason}</span> : null}</td>
                          <td>{charge.chargeType}</td>
                          <td>{folioDetails.folio.currencyCode} {charge.amount.toFixed(2)}</td>
                          <td>{charge.voidedAt ? `Voided: ${charge.voidReason}` : 'Posted'}</td>
                          <td className="space-y-2">
                            {!charge.voidedAt && folioDetails.folio.status === 'Open' && (
                              <>
                                <button
                                  className="block text-red-700 hover:underline"
                                  disabled={saving}
                                  onClick={() => setAdjustmentForm(current => ({
                                    ...current, actionType: 'Void', chargeId: charge.id,
                                    description: `Void ${charge.description}`, reason: '',
                                  }))}
                                >
                                  Select for void
                                </button>
                                <div className="flex flex-wrap gap-1">
                                  <select
                                    className="input-field py-1 text-xs"
                                    aria-label="Transfer charge to window"
                                    value={transferChargeForm[charge.id]?.toWindowId ?? ''}
                                    onChange={event => setTransferChargeForm(current => ({
                                      ...current,
                                      [charge.id]: { toWindowId: event.target.value, reason: current[charge.id]?.reason ?? '' },
                                    }))}
                                  >
                                    <option value="">Transfer to...</option>
                                    {folioWindows.filter(w => w.status === 'Open').map(w => <option key={w.id} value={w.id}>{w.name}</option>)}
                                  </select>
                                  <input
                                    className="input-field py-1 text-xs"
                                    aria-label="Transfer reason"
                                    placeholder="Reason"
                                    value={transferChargeForm[charge.id]?.reason ?? ''}
                                    onChange={event => setTransferChargeForm(current => ({
                                      ...current,
                                      [charge.id]: { toWindowId: current[charge.id]?.toWindowId ?? '', reason: event.target.value },
                                    }))}
                                  />
                                  <button
                                    className="text-xs text-brand-700 hover:underline"
                                    disabled={saving || !transferChargeForm[charge.id]?.toWindowId || !transferChargeForm[charge.id]?.reason?.trim()}
                                    onClick={() => transferFolioCharge(charge.id)}
                                  >
                                    Transfer
                                  </button>
                                </div>
                              </>
                            )}
                          </td>
                        </tr>
                      ))}
                      {folioDetails.charges.length === 0 && <tr><td className="py-3 text-gray-500" colSpan={6}>No charges have been posted.</td></tr>}
                    </tbody>
                  </table>
                </div>
              </section>

              <section className="card space-y-3">
                <h3 className="font-semibold text-gray-900">Payments, deposit application, and refunds</h3>
                <div className="overflow-x-auto">
                  <table className="w-full text-left text-sm">
                    <thead><tr className="border-b text-xs uppercase text-gray-500"><th className="py-2">Type</th><th>Method</th><th>Amount</th><th>Applied</th><th>Refunded</th><th>Status</th></tr></thead>
                    <tbody className="divide-y divide-gray-100">
                      {folioDetails.payments.map(payment => (
                        <tr key={payment.id}>
                          <td className="py-2">{payment.isDeposit ? 'Advance deposit' : 'Folio payment'}</td>
                          <td>{payment.paymentMethod}</td>
                          <td>{payment.currencyCode} {payment.amount.toFixed(2)}</td>
                          <td>{payment.currencyCode} {payment.appliedDepositAmount.toFixed(2)}</td>
                          <td>{payment.currencyCode} {payment.refundedAmount.toFixed(2)}</td>
                          <td>{payment.status}</td>
                        </tr>
                      ))}
                      {folioDetails.payments.length === 0 && <tr><td className="py-3 text-gray-500" colSpan={6}>No payments have been collected.</td></tr>}
                    </tbody>
                  </table>
                </div>
                <div className="grid gap-3 lg:grid-cols-3">
                  <div className="space-y-3 rounded-lg border border-gray-100 p-3">
                    <h4 className="font-medium">Apply advance deposit</h4>
                    <HotelField label="Unapplied deposit"><select className={inputClass} value={depositApplicationForm.paymentId} onChange={event => setDepositApplicationForm({ ...depositApplicationForm, paymentId: event.target.value })}>
                      <option value="">Select unapplied deposit</option>
                      {folioDetails.payments.filter(payment =>
                        payment.isDeposit && payment.amount > payment.refundedAmount + payment.appliedDepositAmount)
                        .map(payment => <option key={payment.id} value={payment.id}>
                          {payment.paymentMethod} · remaining {(payment.amount - payment.refundedAmount - payment.appliedDepositAmount).toFixed(2)}
                        </option>)}
                    </select></HotelField>
                    <HotelField label="Amount to apply"><input className={inputClass} type="number" min="0.01" step="0.01" value={depositApplicationForm.amount} onChange={event => setDepositApplicationForm({ ...depositApplicationForm, amount: event.target.value })} /></HotelField>
                    <button className="btn-secondary w-full" onClick={applyGuestDeposit} disabled={
                      saving || folioDetails.folio.status !== 'Open' || !depositApplicationForm.paymentId || Number(depositApplicationForm.amount) <= 0
                    }>Apply to receivable</button>
                  </div>
                  <div className="space-y-3 rounded-lg border border-gray-100 p-3">
                    <h4 className="font-medium">Collect folio payment</h4>
                    <HotelField label="Open folio window"><select className={inputClass} value={folioPaymentForm.folioWindowId} onChange={event => setFolioPaymentForm({ ...folioPaymentForm, folioWindowId: event.target.value })}>
                      <option value="">Select open window</option>
                      {folioWindows.filter(window => window.status === 'Open').map(window => <option key={window.id} value={window.id}>{window.name}</option>)}
                    </select></HotelField>
                    <HotelField label="Payment amount"><input className={inputClass} type="number" min="0.01" step="0.01" value={folioPaymentForm.amount} onChange={event => setFolioPaymentForm({ ...folioPaymentForm, amount: event.target.value })} /></HotelField>
                    <div className="grid grid-cols-2 gap-2">
                      <HotelField label="Receipt account"><select className={inputClass} value={folioAssetAccountId} onChange={event => setFolioAssetAccountId(event.target.value)}>
                        <option value="">Receipt account</option>
                        {glAccounts.filter(account => account.accountType === 'Asset' && account.normalBalance === 'Debit')
                          .map(account => <option key={account.id} value={account.id}>{account.code}</option>)}
                      </select></HotelField>
                      <HotelField label="Payment method"><select className={inputClass} value={folioPaymentForm.paymentMethod} onChange={event => setFolioPaymentForm({ ...folioPaymentForm, paymentMethod: event.target.value })}>
                        {['Card', 'Cash', 'BankTransfer', 'Other'].map(method => <option key={method}>{method}</option>)}
                      </select></HotelField>
                    </div>
                    <button className="btn-secondary w-full" onClick={collectFolioPayment} disabled={
                      saving || folioDetails.folio.status !== 'Open' || !folioPaymentForm.folioWindowId ||
                      !folioAssetAccountId || Number(folioPaymentForm.amount) <= 0
                    }>Post payment</button>
                  </div>
                  {canFinance && <div className="space-y-3 rounded-lg border border-gray-100 p-3">
                    <h4 className="font-medium">Refund payment / release deposit</h4>
                    <HotelField label="Payment or deposit"><select className={inputClass} value={refundForm.paymentId} onChange={event => setRefundForm({ ...refundForm, paymentId: event.target.value })}>
                      <option value="">Select payment</option>
                      {folioDetails.payments.filter(payment =>
                        payment.status === 'Posted' && payment.amount > payment.refundedAmount)
                        .map(payment => <option key={payment.id} value={payment.id}>
                          {payment.isDeposit ? 'Deposit' : payment.paymentMethod} · refundable {(payment.amount - payment.refundedAmount - (payment.isDeposit ? payment.appliedDepositAmount : 0)).toFixed(2)}
                        </option>)}
                    </select></HotelField>
                    <HotelField label="Refund amount"><input className={inputClass} type="number" min="0.01" step="0.01" value={refundForm.amount} onChange={event => setRefundForm({ ...refundForm, amount: event.target.value })} /></HotelField>
                    <HotelField label="Reason for refund"><input className={inputClass} value={refundForm.reason} onChange={event => setRefundForm({ ...refundForm, reason: event.target.value })} /></HotelField>
                    <button className="btn-secondary w-full" onClick={refundFolioPayment} disabled={
                      saving || folioDetails.folio.status !== 'Open' || !refundForm.paymentId ||
                      !refundForm.reason.trim() || Number(refundForm.amount) <= 0 || !folioAssetAccountId
                    }>Post refund</button>
                  </div>}
                </div>
              </section>

              <section className="card space-y-4">
                <div>
                  <h3 className="font-semibold text-gray-900">Adjustment and void approval</h3>
                  <p className="mt-1 text-sm text-gray-500">A different Owner/Manager must approve the request; approved entries post a reversing or adjustment journal.</p>
                </div>
                <div className="grid gap-3 md:grid-cols-3">
                  <HotelField label="Action"><select className={inputClass} value={adjustmentForm.actionType} onChange={event => setAdjustmentForm(current => ({ ...current, actionType: event.target.value as 'Adjustment' | 'Void' }))}>
                    <option value="Adjustment">Adjustment</option><option value="Void">Void charge</option>
                  </select></HotelField>
                  {adjustmentForm.actionType === 'Adjustment' ? (
                    <>
                      <HotelField label="Open folio window"><select className={inputClass} value={adjustmentForm.folioWindowId} onChange={event => setAdjustmentForm({ ...adjustmentForm, folioWindowId: event.target.value })}>
                        <option value="">Select open window</option>
                        {folioWindows.filter(window => window.status === 'Open').map(window => <option key={window.id} value={window.id}>{window.name}</option>)}
                      </select></HotelField>
                      <HotelField label="Charge code"><select className={inputClass} value={adjustmentForm.chargeCodeId} onChange={event => setAdjustmentForm({ ...adjustmentForm, chargeCodeId: event.target.value })}>
                        <option value="">Select approved charge code</option>
                        {chargeCodes.filter(code => code.isActive && code.requiresApprovalForAdjustment && !['Tax', 'DepositLiability'].includes(code.category))
                          .map(code => <option key={code.id} value={code.id}>{code.code} · {code.name}</option>)}
                      </select></HotelField>
                      <HotelField label="Adjustment amount"><input className={inputClass} type="number" step="0.01" placeholder="Enter amount (+/-)" value={adjustmentForm.amount} onChange={event => setAdjustmentForm({ ...adjustmentForm, amount: event.target.value })} /></HotelField>
                    </>
                  ) : (
                    <HotelField label="Charge to void"><select className={inputClass} value={adjustmentForm.chargeId} onChange={event => setAdjustmentForm({ ...adjustmentForm, chargeId: event.target.value })}>
                      <option value="">Select posted charge to void</option>
                      {folioDetails.charges.filter(charge => !charge.voidedAt)
                        .map(charge => <option key={charge.id} value={charge.id}>{charge.description} · {charge.amount.toFixed(2)}</option>)}
                    </select></HotelField>
                  )}
                  <HotelField label="Description"><input className={inputClass} placeholder="Describe the adjustment" value={adjustmentForm.description} onChange={event => setAdjustmentForm({ ...adjustmentForm, description: event.target.value })} /></HotelField>
                  <HotelField label="Reason"><input className={inputClass} placeholder="Required for approval" value={adjustmentForm.reason} onChange={event => setAdjustmentForm({ ...adjustmentForm, reason: event.target.value })} /></HotelField>
                  <button className="btn-primary" onClick={requestFolioAdjustment} disabled={
                    saving || folioDetails.folio.status !== 'Open' || !adjustmentForm.description.trim() ||
                    !adjustmentForm.reason.trim() ||
                    (adjustmentForm.actionType === 'Adjustment' &&
                      (!adjustmentForm.folioWindowId || !adjustmentForm.chargeCodeId || Number(adjustmentForm.amount) === 0)) ||
                    (adjustmentForm.actionType === 'Void' && !adjustmentForm.chargeId)
                  }>Submit for independent approval</button>
                </div>
                <div className="space-y-2">
                  {folioDetails.adjustments.map(adjustment => (
                    <div key={adjustment.id} className="flex flex-wrap items-center justify-between gap-3 rounded-sm border border-gray-100 p-3 text-sm">
                      <div>
                        <p className="font-medium">{adjustment.actionType} · {adjustment.status} · {adjustment.description}</p>
                        <p className="text-xs text-gray-500">{adjustment.reason}{adjustment.decisionReason ? ` · ${adjustment.decisionReason}` : ''}</p>
                      </div>
                      {canFinance && adjustment.status === 'Pending' && (
                        <div className="flex gap-2">
                          <input className="input-field py-1" aria-label="Decision or rejection reason" placeholder="Decision note / rejection reason" value={adjustmentDecisionReason} onChange={event => setAdjustmentDecisionReason(event.target.value)} />
                          <button className="text-green-700 hover:underline" onClick={() => decideFolioAdjustment(adjustment.id, true)} disabled={saving}>Approve</button>
                          <button className="text-red-700 hover:underline" onClick={() => decideFolioAdjustment(adjustment.id, false)} disabled={saving || !adjustmentDecisionReason.trim()}>Reject</button>
                        </div>
                      )}
                    </div>
                  ))}
                  {folioDetails.adjustments.length === 0 && <p className="text-sm text-gray-500">No adjustment or void requests.</p>}
                </div>
              </section>

              {canFinance && <section className="card flex flex-wrap items-end justify-between gap-4">
                <div className="space-y-2">
                  <h3 className="font-semibold text-gray-900">Settle and close folio</h3>
                  <p className="text-sm text-gray-500">City-ledger settlement creates a Finance AR invoice without posting revenue twice.</p>
                  <label className="block text-sm text-gray-600">
                    Corporate invoice due date
                    <input className={`${inputClass} mt-1`} type="date" value={cityLedgerDueDate} onChange={event => setCityLedgerDueDate(event.target.value)} />
                  </label>
                </div>
                <div className="flex flex-wrap gap-2">
                  <button className="btn-secondary" onClick={settleFolioToCityLedger} disabled={
                    saving || folioDetails.folio.status !== 'Open' || folioDetails.folio.balance <= 0
                  }>City-ledger AR invoice</button>
                  <button className="btn-primary" onClick={closeFolio} disabled={
                    saving || folioDetails.folio.status !== 'Open' || folioDetails.folio.balance !== 0
                  }>Close settled folio</button>
                </div>
              </section>}
            </>
          )}
          {!selectedFolioId && <EmptyState title="Select a folio" description="Choose a reservation to view its charges, payments, approvals, and settlement." />}
        </div>
      )}

      {!loading && tab === 'reports' && (
        <div role="tabpanel" id="hotel-tabpanel-reports" aria-labelledby="hotel-tab-reports" tabIndex={0} className="min-w-0 space-y-5">
          <section className="card flex flex-wrap items-end justify-between gap-4">
            <div>
              <h3 className="font-semibold text-gray-900">Night audit and PMS reports</h3>
              <p className="mt-1 text-sm text-gray-500">Audit close posts nightly room/tax/service charges and an immutable Finance summary.</p>
            </div>
            <div className="flex flex-wrap items-end gap-2">
              <label className="text-sm text-gray-600">Business date
                <input className={`${inputClass} mt-1`} type="date" value={reportDate} onChange={event => setReportDate(event.target.value)} />
              </label>
              <button className="btn-secondary" onClick={() => void loadReportData()} disabled={saving}>Refresh reports</button>
              {isManager && <button className="btn-primary" onClick={() => void closeNightAudit()} disabled={saving || reportData?.audit?.status === 'Closed'}>
                {reportData?.audit?.status === 'Closed' ? 'Audit closed' : 'Close business day'}
              </button>}
            </div>
          </section>

          {reportData && (
            <>
              <section className="grid gap-4 sm:grid-cols-2 xl:grid-cols-5">
                {[
                  ['Occupancy', `${reportData.occupancy.occupancy.toFixed(2)}%`],
                  ['ADR', reportData.occupancy.adr.toFixed(2)],
                  ['RevPAR', reportData.occupancy.revPar.toFixed(2)],
                  ['Room revenue', reportData.occupancy.roomRevenue.toFixed(2)],
                  ['Audited days', String(reportData.occupancy.auditedBusinessDays)],
                ].map(([label, value]) => (
                  <div key={label} className="card"><p className="text-sm text-gray-500">{label}</p><p className="mt-1 text-xl font-bold text-gray-900">{value}</p></div>
                ))}
              </section>
              <section className="grid gap-6 xl:grid-cols-2">
                <div className="card space-y-3">
                  <h3 className="font-semibold text-gray-900">Arrivals and departures</h3>
                  <p className="text-sm text-gray-500">{reportData.arrivals.arrivals.length} arrivals · {reportData.arrivals.departures.length} departures</p>
                  {[...reportData.arrivals.arrivals, ...reportData.arrivals.departures].map(item => (
                    <div key={`${item.id}-${item.checkIn === reportDate ? 'arrival' : 'departure'}`} className="flex justify-between border-t border-gray-100 py-2 text-sm">
                      <span>{item.guestFirstName} {item.guestLastName} · Room {item.roomNumber || 'unassigned'}</span>
                      <span>{item.status} · {item.checkIn === reportDate ? 'Arrival' : 'Departure'}</span>
                    </div>
                  ))}
                  {reportData.arrivals.arrivals.length + reportData.arrivals.departures.length === 0 && <p className="text-sm text-gray-500">No arrivals or departures for this date.</p>}
                </div>
                <div className="card space-y-3">
                  <h3 className="font-semibold text-gray-900">In-house guests</h3>
                  {reportData.inHouse.map(item => (
                    <div key={item.id} className="flex justify-between border-t border-gray-100 py-2 text-sm">
                      <span>{item.guestFirstName} {item.guestLastName} · Room {item.roomNumber}</span>
                      <span>{item.currencyCode} {item.balance.toFixed(2)}</span>
                    </div>
                  ))}
                  {reportData.inHouse.length === 0 && <p className="text-sm text-gray-500">No in-house guests.</p>}
                </div>
                <div className="card space-y-3">
                  <h3 className="font-semibold text-gray-900">Revenue by charge code</h3>
                  {reportData.revenue.map(item => (
                    <div key={item.code} className="flex justify-between border-t border-gray-100 py-2 text-sm">
                      <span>{item.code} · {item.name} <span className="text-gray-500">({item.category})</span></span>
                      <span>{item.amount.toFixed(2)} · {item.chargeCount} postings</span>
                    </div>
                  ))}
                  {reportData.revenue.length === 0 && <p className="text-sm text-gray-500">No folio revenue for this date.</p>}
                </div>
                <div className="card space-y-3">
                  <h3 className="font-semibold text-gray-900">Cancellations and no-shows</h3>
                  <p className="text-sm text-gray-500">{reportData.cancellations.cancelled.length} cancellations · {reportData.cancellations.noShows.length} no-shows · fees {reportData.cancellations.feeTotal.toFixed(2)}</p>
                  {[...reportData.cancellations.cancelled, ...reportData.cancellations.noShows].map((item, index) => (
                    <div key={`${item.id}-${index}`} className="border-t border-gray-100 py-2 text-sm">
                      {item.guestName || `${item.guestFirstName || ''} ${item.guestLastName || ''}`} · {item.status} · {item.checkIn}
                    </div>
                  ))}
                </div>
                <div className="card space-y-3">
                  <h3 className="font-semibold text-gray-900">Housekeeping productivity</h3>
                  {reportData.housekeeping.map((item, index) => (
                    <div key={`${item.staffMemberId || 'unassigned'}-${index}`} className="flex justify-between border-t border-gray-100 py-2 text-sm">
                      <span>{item.staffMemberId || 'Unassigned'}</span>
                      <span>{item.completedTasks} completed · {item.averageMinutes.toFixed(1)} average minutes</span>
                    </div>
                  ))}
                  {reportData.housekeeping.length === 0 && <p className="text-sm text-gray-500">No inspected housekeeping tasks for this date.</p>}
                </div>
              </section>
              {reportData.flash && (
                <section className="card space-y-2">
                  <h3 className="font-semibold text-gray-900">Manager flash report</h3>
                  <p className="text-sm text-gray-600">Open in-house balance {reportData.flash.openInHouseBalance.toFixed(2)} · {reportData.flash.activeHousekeepingTasks} active housekeeping tasks</p>
                  <pre className="max-h-96 overflow-auto rounded-sm bg-gray-50 p-3 text-xs">{JSON.stringify(reportData.flash.report, null, 2)}</pre>
                </section>
              )}
              <section className="card space-y-3">
                <h3 className="font-semibold text-gray-900">Night audit history</h3>
                <p className="text-sm text-gray-500">Recent closed/open audit records for the selected date range context.</p>
                <div className="overflow-x-auto">
                  <table className="w-full text-left text-sm">
                    <thead><tr className="border-b text-xs uppercase text-gray-500"><th className="py-2">Business date</th><th>Status</th><th>Closed at</th><th>Journal</th></tr></thead>
                    <tbody className="divide-y divide-gray-100">
                      {reportData.audits.map(audit => (
                        <tr key={audit.id}>
                          <td className="py-2">{audit.businessDate}</td>
                          <td>{audit.status}</td>
                          <td>{audit.closedAt ? new Date(audit.closedAt).toLocaleString() : '—'}</td>
                          <td className="text-xs text-gray-500">{audit.journalEntryId || '—'}</td>
                        </tr>
                      ))}
                      {reportData.audits.length === 0 && <tr><td className="py-3 text-gray-500" colSpan={4}>No night audits for this period.</td></tr>}
                    </tbody>
                  </table>
                </div>
              </section>
            </>
          )}
        </div>
      )}
    </div>
  );
}
