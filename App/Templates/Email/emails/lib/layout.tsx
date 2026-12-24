import { Html, Head, Body, Container, Section, Row, Column, Tailwind } from '@react-email/components';
import { pixelBasedPreset } from '@react-email/tailwind';
import { Header } from './header';
import { Footer } from './footer';
import { ReactNode } from 'react';

/**
 * LazyTax email colours ("look B"), the same as App/Templates/Logto/*.html:
 * - sky    page background
 * - paper  the card
 * - ink    all main text
 * - muted  labels and footer
 * - link   links, the button and the "Tax" in the wordmark
 * - tint   the blue details box, with its rim
 */
export const brandColors = {
  sky: '#eaf6ff',
  paper: '#fffcf4',
  ink: '#513523',
  muted: '#6e5647',
  link: '#235b82',
  tint: '#dff2ff',
  rim: '#b3e3ff',
};

const systemFont = ['-apple-system', 'BlinkMacSystemFont', "'Segoe UI'", 'Roboto', 'Helvetica', 'Arial', 'sans-serif'];

export const emailTailwindConfig = {
  presets: [pixelBasedPreset],
  theme: {
    extend: {
      colors: brandColors,
      fontFamily: {
        sans: systemFont,
        wordmark: ['Gaegu', ...systemFont],
      },
    },
  },
};

/**
 * Head CSS the inliner cannot produce. The email reads fine without it.
 * - Gaegu is only for the wordmark. Outlook skips @media, so it never loads it.
 * - Outlook gets Arial, or it falls back to Times New Roman.
 * - Apple Mail and Gmail turn addresses and dates into blue links; undo that.
 */
const headCss = (baseUrl: string) => `
@media screen {
  @font-face { font-family: Gaegu; font-weight: 700; src: url(${baseUrl}/images/email/gaegu-lazytax.woff2) format('woff2'); }
}
a[x-apple-data-detectors], u + #body .addr a { color: inherit !important; text-decoration: none !important; font-size: inherit !important; font-family: inherit !important; font-weight: inherit !important; line-height: inherit !important; }
</style>
<!--[if mso]><style>td,p,h1,span,a{font-family:Arial,sans-serif !important}</style><![endif]-->
<style>`;

interface EmailLayoutProps {
  children: ReactNode;
  baseUrl: string;
  supportEmail: string;
  subject: string;
  previewText: string;
}

export const EmailLayout = ({ children, baseUrl, supportEmail, subject, previewText }: EmailLayoutProps) => {
  return (
    <Html lang="en">
      <Tailwind config={emailTailwindConfig}>
        <Head>
          <meta name="viewport" content="width=device-width, initial-scale=1" />
          <meta name="color-scheme" content="light only" />
          <meta name="supported-color-schemes" content="light only" />
          <title>{subject}</title>
          <style dangerouslySetInnerHTML={{ __html: headCss(baseUrl) }} />
        </Head>
        <Body id="body" className="bg-sky font-sans m-0 pt-4 pb-6 px-3">
          {/* Not React Email's Preview: it pads with invisible non-ASCII characters. */}
          <div className="hidden max-h-0 overflow-hidden">{previewText}</div>
          {/* width="600" is for Outlook, which ignores max-width. table-fixed lets long names wrap. */}
          <Container width="600" className="mx-auto max-w-[600px] w-full table-fixed bg-paper rounded-[18px]">
            <Section className="table-fixed">
              <Row className="table-fixed">
                <Column className="px-8 pt-6 pb-4 max-[480px]:px-6">
                  <Header />
                  {children}
                </Column>
              </Row>
            </Section>
          </Container>
          <Container width="600" className="mx-auto max-w-[600px] w-full">
            <Footer baseUrl={baseUrl} supportEmail={supportEmail} />
          </Container>
        </Body>
      </Tailwind>
    </Html>
  );
};
