import * as assert from 'assert';

// You can import and use all API from the 'vscode' module
// as well as import your extension to test it
import * as vscode from 'vscode';
import { fromString, RequestMetadata } from '../../models/requestMetadata';
import { HttpCodeLensProvider } from '../../providers/httpCodeLensProvider';
// import * as myExtension from '../../extension';

suite('Extension Test Suite', () => {
	vscode.window.showInformationMessage('Start all tests.');

	test('Sample test', () => {
		assert.strictEqual(-1, [1, 2, 3].indexOf(5));
		assert.strictEqual(-1, [1, 2, 3].indexOf(0));
	});

	test('Signature certificate metadata is recognized case-insensitively', () => {
		assert.strictEqual(fromString('signature-certificate'), RequestMetadata.SignatureCertificate);
		assert.strictEqual(fromString('signature-certificate-key'), RequestMetadata.SignatureCertificateKey);
		assert.strictEqual(fromString('signature-gen-certificate'), RequestMetadata.SignatureGenCertificate);
		assert.strictEqual(fromString('signature-gen-certificate-key'), RequestMetadata.SignatureGenCertificateKey);
		assert.strictEqual(fromString('content-digest-hash'), RequestMetadata.SignatureGenContentDigestHash);
	});

	test('Sample Signature code lens requires both generation certificate attributes', async () => {
		const provider = new HttpCodeLensProvider();
		const cancellation = new vscode.CancellationTokenSource();
		const withCertificateMetadata = await vscode.workspace.openTextDocument({
			language: 'chttp',
			content: '# @signature-gen-certificate cert.pfx\n# @signature-gen-certificate-key cert.key\nGET https://localhost/ HTTP/2'
		});
		const withoutKeyMetadata = await vscode.workspace.openTextDocument({
			language: 'chttp',
			content: '# @signature-gen-certificate cert.pfx\nGET https://localhost/ HTTP/2'
		});

		const signatureLenses = await provider.provideCodeLenses(withCertificateMetadata, cancellation.token);
		assert.deepStrictEqual(signatureLenses.map(lens => lens.command?.title), ['Send Request', 'Sample Signature']);

		const regularLenses = await provider.provideCodeLenses(withoutKeyMetadata, cancellation.token);
		assert.deepStrictEqual(regularLenses.map(lens => lens.command?.title), ['Send Request']);
		cancellation.dispose();
	});
});
