import { useState } from 'react';
import { Camera, UserCircle } from 'lucide-react';
import { useAuth } from '../../hooks/useAuth';

const allowedPhotoTypes = new Set(['image/jpeg', 'image/png', 'image/webp', 'image/gif']);
const maxPhotoSize = 10 * 1024 * 1024;

export function UserProfilePage() {
  const {
    user, profilePhotoUrl, profileLoading, profileError, uploadProfilePhoto,
  } = useAuth();
  const [photoFile, setPhotoFile] = useState<File | null>(null);
  const [saving, setSaving] = useState(false);
  const [message, setMessage] = useState<{ text: string; isError: boolean } | null>(null);

  const selectPhoto = (file: File | null) => {
    setMessage(null);
    if (!file) {
      setPhotoFile(null);
      return;
    }
    if (!allowedPhotoTypes.has(file.type)) {
      setPhotoFile(null);
      setMessage({ text: 'Choose a JPEG, PNG, WebP, or GIF image.', isError: true });
      return;
    }
    if (file.size > maxPhotoSize) {
      setPhotoFile(null);
      setMessage({ text: 'The profile photo must be 10 MB or smaller.', isError: true });
      return;
    }
    setPhotoFile(file);
  };

  const uploadPhoto = async () => {
    if (!photoFile) return;
    setSaving(true);
    setMessage(null);
    try {
      await uploadProfilePhoto(photoFile);
      setPhotoFile(null);
      setMessage({ text: 'Profile photo updated.', isError: false });
    } catch (error) {
      setMessage({
        text: error instanceof Error ? error.message : 'Failed to upload profile photo.',
        isError: true,
      });
    } finally {
      setSaving(false);
    }
  };

  return (
    <div className="mx-auto max-w-2xl space-y-6">
      <header>
        <h2 className="text-xl font-semibold text-gray-900">My profile</h2>
        <p className="mt-1 text-sm text-gray-600">Manage your tenant account profile picture.</p>
      </header>

      <section className="card space-y-5 p-6">
        <div className="flex items-center gap-4">
          <div className="flex h-20 w-20 shrink-0 items-center justify-center overflow-hidden rounded-full bg-brand-50 text-brand-600">
            {profilePhotoUrl
              ? <img src={profilePhotoUrl} alt="Your profile" className="h-full w-full object-cover" />
              : <UserCircle size={42} aria-hidden="true" />}
          </div>
          <div className="min-w-0">
            <p className="truncate font-medium text-gray-900">{user?.email}</p>
            <p className="mt-1 text-sm text-gray-500">{user?.role}</p>
          </div>
        </div>

        {profileLoading && <p role="status" className="text-sm text-gray-500">Loading profile…</p>}
        {profileError && <p role="alert" className="text-sm text-red-700">{profileError}</p>}

        <div className="space-y-3 border-t border-gray-100 pt-4">
          <label className="block text-sm font-medium text-gray-700" htmlFor="profile-photo">
            Upload a profile picture
          </label>
          <input
            id="profile-photo"
            type="file"
            accept="image/jpeg,image/png,image/webp,image/gif"
            onChange={event => {
              selectPhoto(event.currentTarget.files?.[0] ?? null);
              event.currentTarget.value = '';
            }}
            className="block w-full text-sm text-gray-600 file:mr-3 file:rounded-md file:border-0 file:bg-gray-100 file:px-3 file:py-2 file:font-medium file:text-gray-700 hover:file:bg-gray-200"
          />
          <p className="text-xs text-gray-500">JPEG, PNG, WebP, or GIF. Maximum size: 10 MB.</p>
          {photoFile && <p className="text-sm text-gray-600">Selected: {photoFile.name}</p>}
          <button type="button" onClick={() => void uploadPhoto()} disabled={!photoFile || saving} className="btn-primary">
            <Camera size={16} className="mr-2" />
            {saving ? 'Uploading…' : 'Upload picture'}
          </button>
        </div>

        {message && (
          <p role={message.isError ? 'alert' : 'status'}
            className={`rounded-md p-3 text-sm ${message.isError ? 'bg-red-50 text-red-700' : 'bg-green-50 text-green-800'}`}>
            {message.text}
          </p>
        )}
      </section>
    </div>
  );
}
