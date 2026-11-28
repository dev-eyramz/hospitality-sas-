import { useState } from 'react';
import { Link, useLocation, useNavigate } from 'react-router-dom';
import { api } from '../../lib/api';

type EntityChoice = 'Individual' | 'Team';
type TeamKind = 'Institution' | 'Group';

/**
 * The Individual/Team fork, and the KYC/KYB fork beneath Team, are
 * the two decisions the product spec calls out explicitly. Both are
 * plain radio choices made up front, before any other field renders —
 * KYC (Individual) and KYB (Team) genuinely ask for different things,
 * so showing both sets at once would just be confusing.
 *
 * Submission lands in PendingApproval — there's no password field
 * here. Credentials are generated and delivered by the tenant admin
 * on approval (see CustomerAccountService.ApproveAsync); this form's
 * job is only to capture identity + KYC/KYB + consent.
 */
export function RegisterPage() {
  const navigate = useNavigate();
  const location = useLocation();
  const isCheckoutRequest = Boolean(
    location.state &&
    typeof location.state === 'object' &&
    'checkoutDraft' in location.state,
  );
  const [entityChoice, setEntityChoice] = useState<EntityChoice>('Individual');
  const [teamKind, setTeamKind] = useState<TeamKind>('Institution');

  const [email, setEmail] = useState('');
  const [phone, setPhone] = useState('');
  const [firstName, setFirstName] = useState('');
  const [lastName, setLastName] = useState('');
  const [teamName, setTeamName] = useState('');
  const [adminName, setAdminName] = useState('');

  // KYC (Individual)
  const [idType, setIdType] = useState('');
  const [idNumber, setIdNumber] = useState('');
  const [address, setAddress] = useState('');
  // KYB (Team)
  const [businessRegNumber, setBusinessRegNumber] = useState('');
  const [businessAddress, setBusinessAddress] = useState('');

  const [acceptedTerms, setAcceptedTerms] = useState(false);
  const [acceptedPrivacy, setAcceptedPrivacy] = useState(false);
  const [emailMarketingOptIn, setEmailMarketingOptIn] = useState(false);
  const [smsMarketingOptIn, setSmsMarketingOptIn] = useState(false);

  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [submitted, setSubmitted] = useState(false);
  // Documents are chosen up front but uploaded right after the
  // application is created (the upload endpoint needs its account id).
  const [files, setFiles] = useState<File[]>([]);
  const [uploadWarning, setUploadWarning] = useState<string | null>(null);

  async function handleSubmit(e: React.FormEvent) {
    e.preventDefault();
    setError(null);

    if (!acceptedTerms || !acceptedPrivacy) {
      setError('You must accept the Terms of Service and Privacy Policy to continue.');
      return;
    }

    setSubmitting(true);
    try {
      let created: { customerAccountId: string };
      if (entityChoice === 'Individual') {
        created = await api.post('/auth/register/individual', {
          email, phone: phone || null, firstName, lastName,
          kycData: { idType, idNumber, address },
          acceptedTerms, acceptedPrivacy,
          emailMarketingOptIn, smsMarketingOptIn,
        });
      } else {
        created = await api.post('/auth/register/team', {
          email, phone: phone || null, teamName, adminName, teamKind,
          kybData: teamKind === 'Institution'
            ? { businessRegNumber, businessAddress }
            : { address: businessAddress },
          acceptedTerms, acceptedPrivacy,
          emailMarketingOptIn, smsMarketingOptIn,
        });
      }

      const failed: string[] = [];
      for (const file of files) {
        const form = new FormData();
        form.append('documentType', entityChoice === 'Individual' ? 'GovernmentId' : 'BusinessRegistration');
        form.append('file', file);
        try {
          await api.upload(`/register/${created.customerAccountId}/files`, form);
        } catch (err) {
          failed.push(`${file.name}: ${err instanceof Error ? err.message : 'failed'}`);
        }
      }
      if (failed.length) {
        setUploadWarning(`Your application was received, but some documents could not be uploaded (${failed.join('; ')}). The team may contact you for them.`);
      }
      setSubmitted(true);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Registration failed. Please try again.');
    } finally {
      setSubmitting(false);
    }
  }

  if (submitted) {
    return (
      <div className="max-w-md mx-auto mt-16 p-6 text-center">
        <h1 className="text-xl font-semibold mb-2">Registration received</h1>
        <p className="text-gray-600 mb-6">
          We've sent your application for review. You'll get an email
          {phone ? ' and text' : ''} with your login details once it's approved.
        </p>
        {uploadWarning && <p className="text-sm text-amber-700 mb-6">{uploadWarning}</p>}
        <div className="flex flex-col items-center gap-3">
          <button
            className="text-brand-600 underline"
            onClick={() => navigate('/', { state: location.state })}
          >
            Return to the shop
          </button>
          <Link to="/login" state={location.state} className="text-sm text-brand-600 underline">
            Already approved? Log in
          </Link>
        </div>
      </div>
    );
  }

  return (
    <div className="max-w-lg mx-auto mt-8 p-6">
      <h1 className="text-xl font-semibold mb-2">Request a customer account</h1>
      <p className="mb-6 text-sm text-gray-600">
        The store reviews account requests before issuing sign-in details.
      </p>

      {/* Entity-type fork */}
      {isCheckoutRequest ? (
        <p className="mb-6 text-sm text-gray-600">Storefront orders require an Individual customer account.</p>
      ) : (
        <div className="flex gap-3 mb-6">
          {(['Individual', 'Team'] as const).map((choice) => (
            <button
              key={choice}
              type="button"
              onClick={() => setEntityChoice(choice)}
              className={`flex-1 py-2 rounded-lg border text-sm font-medium ${
                entityChoice === choice
                  ? 'border-brand-600 bg-brand-50 text-brand-700'
                  : 'border-gray-200 text-gray-600'
              }`}
            >
              {choice === 'Individual' ? 'Just me' : 'Team / Institution / Family'}
            </button>
          ))}
        </div>
      )}

      <form onSubmit={handleSubmit} className="space-y-4">
        <input className="w-full border rounded-lg px-3 py-2" placeholder="Email"
          type="email" value={email} onChange={(e) => { setEmail(e.target.value); setEmailMarketingOptIn(false); }} required />
        <input className="w-full border rounded-lg px-3 py-2" placeholder="Phone (optional)"
          value={phone} onChange={(e) => { setPhone(e.target.value); setSmsMarketingOptIn(false); }} />

        {entityChoice === 'Individual' ? (
          <>
            <div className="grid grid-cols-2 gap-3">
              <input className="border rounded-lg px-3 py-2" placeholder="First name"
                value={firstName} onChange={(e) => setFirstName(e.target.value)} required />
              <input className="border rounded-lg px-3 py-2" placeholder="Last name"
                value={lastName} onChange={(e) => setLastName(e.target.value)} required />
            </div>
            <fieldset className="border rounded-lg p-3 space-y-3">
              <legend className="text-sm font-medium text-gray-500 px-1">Identity verification (KYC)</legend>
              <input className="w-full border rounded-lg px-3 py-2" placeholder="ID type (e.g. National ID, Passport)"
                value={idType} onChange={(e) => setIdType(e.target.value)} required />
              <input className="w-full border rounded-lg px-3 py-2" placeholder="ID number"
                value={idNumber} onChange={(e) => setIdNumber(e.target.value)} required />
              <input className="w-full border rounded-lg px-3 py-2" placeholder="Address"
                value={address} onChange={(e) => setAddress(e.target.value)} required />
            </fieldset>
          </>
        ) : (
          <>
            <div className="flex gap-3">
              {(['Institution', 'Group'] as const).map((kind) => (
                <button
                  key={kind}
                  type="button"
                  onClick={() => setTeamKind(kind)}
                  className={`flex-1 py-1.5 rounded-lg border text-sm ${
                    teamKind === kind ? 'border-brand-600 bg-brand-50 text-brand-700' : 'border-gray-200 text-gray-600'
                  }`}
                >
                  {kind === 'Institution' ? 'Institution / Organization' : 'Family or Friends'}
                </button>
              ))}
            </div>
            <input className="w-full border rounded-lg px-3 py-2" placeholder={teamKind === 'Institution' ? 'Organization name' : 'Group name'}
              value={teamName} onChange={(e) => setTeamName(e.target.value)} required />
            <input className="w-full border rounded-lg px-3 py-2" placeholder="Your name (as admin)"
              value={adminName} onChange={(e) => setAdminName(e.target.value)} required />
            <fieldset className="border rounded-lg p-3 space-y-3">
              <legend className="text-sm font-medium text-gray-500 px-1">
                {teamKind === 'Institution' ? 'Business verification (KYB)' : 'Contact details'}
              </legend>
              {teamKind === 'Institution' && (
                <input className="w-full border rounded-lg px-3 py-2" placeholder="Business registration number"
                  value={businessRegNumber} onChange={(e) => setBusinessRegNumber(e.target.value)} required />
              )}
              <input className="w-full border rounded-lg px-3 py-2" placeholder="Address"
                value={businessAddress} onChange={(e) => setBusinessAddress(e.target.value)} required />
            </fieldset>
          </>
        )}

        <div>
          <label className="block text-sm font-medium text-gray-500 mb-1">
            Supporting documents ({entityChoice === 'Individual' ? 'photo of your ID' : 'registration certificate or similar'})
          </label>
          <input type="file" multiple accept="image/jpeg,image/png,image/webp,application/pdf"
            className="block w-full text-sm text-gray-600"
            onChange={(e) => setFiles(Array.from(e.target.files ?? []).slice(0, 6))} />
          <p className="text-xs text-gray-400 mt-1">JPEG, PNG, WebP or PDF · up to 5 MB each · max 6 files. Visible only to the venue's admin team.</p>
        </div>

        <label className="flex items-start gap-2 text-sm text-gray-600">
          <input type="checkbox" className="mt-1" checked={acceptedTerms}
            onChange={(e) => setAcceptedTerms(e.target.checked)} />
          I accept the Terms of Service
        </label>
        <label className="flex items-start gap-2 text-sm text-gray-600">
          <input type="checkbox" className="mt-1" checked={acceptedPrivacy}
            onChange={(e) => setAcceptedPrivacy(e.target.checked)} />
          I accept the Privacy Policy
        </label>
        <fieldset className="rounded-lg border p-3 space-y-3">
          <legend className="px-1 text-sm font-medium text-gray-600">Optional marketing messages</legend>
          <p className="text-xs text-gray-500">These choices are separate from account, order, and meal-order updates. You can change them later.</p>
          <label className="flex items-start gap-2 text-sm text-gray-600">
            <input type="checkbox" className="mt-1" checked={emailMarketingOptIn}
              onChange={(e) => setEmailMarketingOptIn(e.target.checked)} />
            I agree to receive marketing emails.
          </label>
          <label className="flex items-start gap-2 text-sm text-gray-600">
            <input type="checkbox" className="mt-1" checked={smsMarketingOptIn} disabled={!phone.trim()}
              onChange={(e) => setSmsMarketingOptIn(e.target.checked)} />
            I agree to receive marketing SMS messages.
          </label>
        </fieldset>

        {error && <p role="alert" className="text-sm">{error}</p>}

        <button type="submit" disabled={submitting}
          className="w-full bg-brand-600 text-white rounded-lg py-2.5 font-medium disabled:opacity-50">
          {submitting ? 'Submitting…' : 'Submit application'}
        </button>
        <button type="button" onClick={() => navigate('/', { state: location.state })}
          className="w-full text-sm text-brand-600 underline">
          Return to the shop
        </button>
      </form>
    </div>
  );
}
