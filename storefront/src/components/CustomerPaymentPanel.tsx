import { useEffect, useMemo, useRef, useState, type FormEvent } from 'react';
import { api } from '../lib/api';

interface CollectionPartner {
  paypartnerCode: string;
  transType: string;
  name: string | null;
}

interface PaymentResult {
  paymentId: string;
  status: string;
  clientSecret: string | null;
  redirectHtml: string | null;
}

interface CustomerPaymentStatus {
  status: string;
  createdAt: string;
  succeededAt: string | null;
}

export function CustomerPaymentPanel({
  orderId,
  initialPaymentType = 'MOMO',
  onClose,
  onPaymentUpdate,
}: {
  orderId: string;
  initialPaymentType?: 'MOMO' | 'CARD';
  onClose: () => void;
  onPaymentUpdate: (result: PaymentResult) => void;
}) {
  const onPaymentUpdateRef = useRef(onPaymentUpdate);
  onPaymentUpdateRef.current = onPaymentUpdate;
  const [partners, setPartners] = useState<CollectionPartner[]>([]);
  const [loading, setLoading] = useState(true);
  const [loadingError, setLoadingError] = useState('');
  const [paymentType, setPaymentType] = useState<'MOMO' | 'CARD'>(initialPaymentType);
  const [partnerCode, setPartnerCode] = useState('');
  const [phone, setPhone] = useState('');
  const [cardNumber, setCardNumber] = useState('');
  const [cardName, setCardName] = useState('');
  const [expiryMonth, setExpiryMonth] = useState('');
  const [expiryYear, setExpiryYear] = useState('');
  const [cvv, setCvv] = useState('');
  const [narration, setNarration] = useState('');
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState('');
  const [result, setResult] = useState<PaymentResult | null>(null);

  useEffect(() => {
    let active = true;
    setLoading(true);
    setLoadingError('');
    Promise.all([
      api.get<CollectionPartner[]>(`/orders/${orderId}/collection-partners`),
      api.get<CustomerPaymentStatus | undefined>(`/orders/${orderId}/payment-status`),
    ])
      .then(([items, paymentStatus]) => {
        if (!active) return;
        setPartners(items);
        if (paymentStatus?.status.toLowerCase() === 'pending'
          || paymentStatus?.status.toLowerCase() === 'succeeded') {
          const payment = {
            paymentId: '',
            status: paymentStatus.status,
            clientSecret: null,
            redirectHtml: null,
          };
          setResult(payment);
          onPaymentUpdateRef.current(payment);
        } else if (paymentStatus?.status.toLowerCase() === 'failed') {
          setError('Your previous payment failed. You can try another payment method.');
          onPaymentUpdateRef.current({
            paymentId: '',
            status: paymentStatus.status,
            clientSecret: null,
            redirectHtml: null,
          });
        }
      })
      .catch(err => {
        if (active) setLoadingError(err instanceof Error ? err.message : 'Could not load payment methods.');
      })
      .finally(() => {
        if (active) setLoading(false);
      });
    return () => { active = false; };
  }, [orderId]);

  useEffect(() => {
    if (result?.status.toLowerCase() !== 'pending') return;
    const timer = setInterval(() => {
      void api.get<CustomerPaymentStatus | undefined>(`/orders/${orderId}/payment-status`)
        .then(paymentStatus => {
          if (paymentStatus?.status.toLowerCase() === 'succeeded') {
            setResult(current => current ? { ...current, status: paymentStatus.status } : current);
            onPaymentUpdateRef.current({
              paymentId: '',
              status: paymentStatus.status,
              clientSecret: null,
              redirectHtml: null,
            });
          } else if (paymentStatus?.status.toLowerCase() === 'failed') {
            setResult(null);
            setError('The provider declined the payment. You can try again with another method.');
            onPaymentUpdateRef.current({
              paymentId: '',
              status: paymentStatus.status,
              clientSecret: null,
              redirectHtml: null,
            });
          }
        })
        .catch(err => setError(err instanceof Error ? err.message : 'Could not refresh payment status.'));
    }, 5000);
    return () => clearInterval(timer);
  }, [orderId, result?.status]);

  const availablePartners = useMemo(
    () => partners.filter(partner => partner.transType.toUpperCase() === paymentType),
    [partners, paymentType],
  );

  useEffect(() => {
    if (!availablePartners.some(partner => partner.paypartnerCode === partnerCode))
      setPartnerCode(availablePartners[0]?.paypartnerCode ?? '');
  }, [availablePartners, partnerCode]);

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    if (!partnerCode) {
      setError('Select an available payment provider.');
      return;
    }

    setSubmitting(true);
    setError('');
    try {
      const payment = await api.post<PaymentResult>(`/orders/${orderId}/payment`, {
        partnerCode,
        accountNoOrCardNoOrMSISDN: paymentType === 'CARD' ? cardNumber.replace(/\s/g, '') : phone.trim(),
        accountName: paymentType === 'CARD' ? cardName.trim() : null,
        expiryDateMonth: paymentType === 'CARD' ? Number(expiryMonth) : 0,
        expiryDateYear: paymentType === 'CARD' ? Number(expiryYear) : 0,
        cvv: paymentType === 'CARD' ? cvv : null,
        narration: narration.trim() || `Storefront order ${orderId.slice(0, 8)}`,
      });
      setResult(payment);
      setCardNumber('');
      setCardName('');
      setExpiryMonth('');
      setExpiryYear('');
      setCvv('');
      onPaymentUpdateRef.current(payment);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Could not start the payment.');
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <div className="fixed inset-0 z-50 flex items-center justify-center bg-black/50 p-4" onMouseDown={event => {
      if (event.target === event.currentTarget) onClose();
    }}>
      <section
        role="dialog"
        aria-modal="true"
        aria-labelledby="customer-payment-title"
        className="max-h-[90vh] w-full max-w-xl overflow-y-auto rounded-2xl bg-white p-5 shadow-xl"
      >
        <div className="mb-4 flex items-start justify-between gap-4">
          <div>
            <h2 id="customer-payment-title" className="text-lg font-semibold">Pay for your order</h2>
            <p className="mt-1 text-sm text-gray-500">Choose card or mobile money. Card details are sent to the payment provider and are not saved.</p>
          </div>
          <button type="button" className="rounded-lg border px-3 py-1.5 text-sm" onClick={onClose}>Close</button>
        </div>

        {loading && <p className="text-sm text-gray-500">Loading available payment providers…</p>}
        {loadingError && <p role="alert" className="mb-3 rounded-lg bg-red-50 p-3 text-sm text-red-700">{loadingError}</p>}
        {!loading && !loadingError && partners.length === 0 && (
          <p role="alert" className="rounded-lg bg-amber-50 p-3 text-sm text-amber-800">No card or mobile-money collection providers are configured for this storefront.</p>
        )}

        {result ? (
          <div className="space-y-4">
            <p role="status" className="rounded-lg bg-blue-50 p-3 text-sm text-blue-800">
              Payment status: {result.status}. {result.status.toLowerCase() === 'pending' && 'Mobile-money payments may require approval on your phone.'}
            </p>
            {result.redirectHtml && (
              <iframe
                title="Secure card payment verification"
                sandbox="allow-forms allow-scripts allow-top-navigation-by-user-activation"
                srcDoc={result.redirectHtml}
                className="h-96 w-full rounded-lg border"
              />
            )}
            {result.status.toLowerCase() === 'pending' && (
              <p className="text-xs text-gray-500">Keep this page open while the provider confirms your payment. Your order status will update after confirmation.</p>
            )}
          </div>
        ) : (
          <form onSubmit={submit} className="space-y-4">
            {error && <p role="alert" className="rounded-lg bg-red-50 p-3 text-sm text-red-700">{error}</p>}
            <div className="flex gap-2">
              {(['MOMO', 'CARD'] as const).map(type => (
                <button
                  type="button"
                  key={type}
                  onClick={() => setPaymentType(type)}
                  aria-pressed={paymentType === type}
                  className={`rounded-lg border px-4 py-2 text-sm ${paymentType === type ? 'border-brand-600 bg-brand-50 text-brand-700' : 'border-gray-200 text-gray-600'}`}
                >
                  {type === 'MOMO' ? 'Mobile money' : 'Card'}
                </button>
              ))}
            </div>

            <label className="block text-sm font-medium text-gray-700">
              {paymentType === 'MOMO' ? 'Mobile-money provider' : 'Card payment provider'}
              <select
                required
                value={partnerCode}
                onChange={event => setPartnerCode(event.target.value)}
                className="mt-1 w-full rounded-lg border px-3 py-2"
                disabled={loading || availablePartners.length === 0}
              >
                <option value="">Select provider</option>
                {availablePartners.map(partner => (
                  <option key={partner.paypartnerCode} value={partner.paypartnerCode}>
                    {partner.name || partner.paypartnerCode}
                  </option>
                ))}
              </select>
            </label>

            {paymentType === 'MOMO' ? (
              <label className="block text-sm font-medium text-gray-700">
                Mobile-money number
                <input
                  type="tel"
                  required
                  maxLength={100}
                  autoComplete="tel"
                  value={phone}
                  onChange={event => setPhone(event.target.value)}
                  className="mt-1 w-full rounded-lg border px-3 py-2"
                  placeholder="Phone number linked to mobile money"
                />
              </label>
            ) : (
              <div className="grid gap-3 sm:grid-cols-2">
                <label className="text-sm font-medium text-gray-700 sm:col-span-2">
                  Cardholder name
                  <input required autoComplete="cc-name" maxLength={120} value={cardName} onChange={event => setCardName(event.target.value)} className="mt-1 w-full rounded-lg border px-3 py-2" />
                </label>
                <label className="text-sm font-medium text-gray-700 sm:col-span-2">
                  Card number
                  <input required inputMode="numeric" autoComplete="cc-number" maxLength={100} value={cardNumber} onChange={event => setCardNumber(event.target.value)} className="mt-1 w-full rounded-lg border px-3 py-2" />
                </label>
                <label className="text-sm font-medium text-gray-700">
                  Expiry month
                  <input required type="number" min="1" max="12" autoComplete="cc-exp-month" value={expiryMonth} onChange={event => setExpiryMonth(event.target.value)} className="mt-1 w-full rounded-lg border px-3 py-2" placeholder="MM" />
                </label>
                <label className="text-sm font-medium text-gray-700">
                  Expiry year (2 digits)
                  <input required type="number" min="0" max="99" autoComplete="cc-exp-year" value={expiryYear} onChange={event => setExpiryYear(event.target.value)} className="mt-1 w-full rounded-lg border px-3 py-2" placeholder="YY" />
                </label>
                <label className="text-sm font-medium text-gray-700">
                  Security code
                  <input required inputMode="numeric" autoComplete="cc-csc" maxLength={4} value={cvv} onChange={event => setCvv(event.target.value)} className="mt-1 w-full rounded-lg border px-3 py-2" />
                </label>
              </div>
            )}

            <label className="block text-sm font-medium text-gray-700">
              Payment note (optional)
              <input maxLength={160} value={narration} onChange={event => setNarration(event.target.value)} className="mt-1 w-full rounded-lg border px-3 py-2" />
            </label>

            <button
              type="submit"
              disabled={submitting || loading || !!loadingError || !partnerCode}
              className="w-full rounded-lg bg-brand-600 px-4 py-2.5 font-medium text-white disabled:opacity-50"
            >
              {submitting ? 'Connecting to provider…' : 'Continue to payment'}
            </button>
          </form>
        )}
      </section>
    </div>
  );
}
