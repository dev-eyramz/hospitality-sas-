import { Link } from 'react-router-dom';
import { useStorefrontSettings } from '../hooks/useStorefrontSettings';

export function StorefrontLegalPage({ type }: { type: 'terms' | 'privacy' }) {
  const { settings, error } = useStorefrontSettings();
  const title = type === 'terms' ? 'Terms and conditions' : 'Privacy policy';
  const content = type === 'terms' ? settings?.termsAndConditions : settings?.privacyPolicy;

  return (
    <main className="mx-auto max-w-3xl px-4 py-8">
      <Link to="/" className="text-sm text-brand-600">← Back to shop</Link>
      <h1 className="mt-5 text-2xl font-semibold">{title}</h1>
      {!settings
        ? <p className="mt-4 text-sm text-gray-500">{error ?? 'Loading store policies…'}</p>
        : content
        ? <p className="mt-4 whitespace-pre-wrap text-sm leading-6">{content}</p>
        : <p className="mt-4 text-sm text-gray-500">This store has not published this page.</p>}
    </main>
  );
}
