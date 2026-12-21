// Sign-in shared by the walkthroughs. Uses the development host's user (appsettings.Development.json); override it with
// DOTFOUNDRY_E2E_EMAIL / DOTFOUNDRY_E2E_PASSWORD.
export const admin = { email: process.env.DOTFOUNDRY_E2E_EMAIL ?? 'admin@dotfoundry.local', password: process.env.DOTFOUNDRY_E2E_PASSWORD ?? 'Admin12345678' };

export async function signIn(page, base, user = admin) {
  await page.goto(base + '/account/login');
  // The screen is interactive: input typed before the circuit connects is lost, so wait a little and retry if the
  // server did not receive the value (it rejects the sign-in).
  for (let attempt = 1; attempt <= 3; attempt++) {
    await page.getByLabel('Email').waitFor();
    await page.waitForTimeout(700);
    await page.getByLabel('Email').fill(user.email);
    await page.getByLabel('Password').fill(user.password);
    await page.waitForTimeout(400);
    await page.getByRole('button', { name: 'Sign in', exact: true }).click();
    const account = page.getByRole('button', { name: 'Account' });
    const rejected = page.getByText('The email or the password is not right.');
    // A password set by an administrator must be changed on sign-in: set another one and remember it for the user.
    const change = page.getByText('Choose your own password');
    await Promise.race([account.waitFor({ timeout: 15000 }), rejected.waitFor({ timeout: 15000 }), change.waitFor({ timeout: 15000 })]);
    if (await change.count()) {
      const own = user.password + '-own';
      await page.getByLabel('New password', { exact: true }).fill(own);
      await page.getByLabel('Repeat the new password').fill(own);
      await page.waitForTimeout(400);
      await page.getByRole('button', { name: 'Change password and sign in' }).click();
      user.password = own;
      await account.waitFor({ timeout: 15000 });
      return;
    }
    if (await account.count()) return;
    if (attempt === 3) throw new Error('sign in rejected three times for ' + user.email);
  }
}

export async function signOut(page) {
  await page.getByRole('button', { name: 'Account' }).click();
  await page.getByRole('menuitem', { name: 'Sign out' }).click();
  await page.getByRole('heading', { name: 'Sign in' }).waitFor();
}
