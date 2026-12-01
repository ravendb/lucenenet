/* 
 * Licensed to the Apache Software Foundation (ASF) under one or more
 * contributor license agreements.  See the NOTICE file distributed with
 * this work for additional information regarding copyright ownership.
 * The ASF licenses this file to You under the Apache License, Version 2.0
 * (the "License"); you may not use this file except in compliance with
 * the License.  You may obtain a copy of the License at
 * 
 * http://www.apache.org/licenses/LICENSE-2.0
 * 
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
 */

using System;
using System.Reflection;
using NUnit.Framework;

using WhitespaceAnalyzer = Lucene.Net.Analysis.WhitespaceAnalyzer;
using Document = Lucene.Net.Documents.Document;
using Field = Lucene.Net.Documents.Field;
using RAMDirectory = Lucene.Net.Store.RAMDirectory;
using LuceneTestCase = Lucene.Net.Util.LuceneTestCase;

namespace Lucene.Net.Index
{
	[TestFixture]
	public class TestTermLookups : LuceneTestCase
	{
		private const int Segments = 4;
		private const int DocsPerSegment = 2000;

		[Test]
		public virtual void TestBufferComparisonMatchesTermComparison()
		{
			MethodInfo compareTermTo = typeof(TermBuffer).GetMethod("CompareTermTo", BindingFlags.Instance | BindingFlags.NonPublic);
			Assert.IsNotNull(compareTermTo);

			string[] fields = { "a", "b", "body", "id" };
			string[] texts = { "", "a", "ab", "abc", "b", "😀", "￿", "z\uD800", "ש", "aa\u0000" };
			Random random = new Random(27880);

			for (int i = 0; i < 20000; i++)
			{
				Term term = new Term(fields[random.Next(fields.Length)], texts[random.Next(texts.Length)] + texts[random.Next(texts.Length)]);
				Term other = new Term(fields[random.Next(fields.Length)], texts[random.Next(texts.Length)] + texts[random.Next(texts.Length)]);

				TermBuffer buffer = new TermBuffer();
				buffer.Set(other);

				int expected = Math.Sign(term.CompareTo(buffer.ToTerm()));
				int actual = Math.Sign((int) compareTermTo.Invoke(buffer, new object[] { term }));
				Assert.AreEqual(expected, actual, term + " vs " + other);
			}
		}

		[Test]
		public virtual void TestLookupsFindTheSameTermsInEveryOrder()
		{
			RAMDirectory dir = CreateIndex();
			IndexReader reader = IndexReader.Open(dir, true, null);
			TermDocs termDocs = reader.TermDocs(null);
			Random random = new Random(1);

			// in order, which scans the cached enum, then randomly, which seeks, with missing terms on the way
			for (int pass = 0; pass < 2; pass++)
			{
				for (int i = 0; i < Segments * DocsPerSegment * 2; i++)
				{
					int n = pass == 0 ? i / 2 : random.Next(Segments * DocsPerSegment);
					bool missing = (i & 1) == 1;
					termDocs.Seek(new Term("id", missing ? Id(n) + "-missing" : Id(n)), null);
					Assert.AreEqual(!missing, termDocs.Next(null), Id(n));
				}
			}

			termDocs.Seek(new Term("nosuchfield", Id(1)), null);
			Assert.IsFalse(termDocs.Next(null));

			termDocs.Close();
			reader.Close();
			dir.Close();
		}

		[Test]
		public virtual void TestApplyingDeletesFindsEveryTerm()
		{
			RAMDirectory dir = CreateIndex();
			IndexWriter writer = new IndexWriter(dir, new WhitespaceAnalyzer(), false, IndexWriter.MaxFieldLength.UNLIMITED, null);
			for (int n = 0; n < Segments * DocsPerSegment; n += 3)
				writer.DeleteDocuments(new Term("id", Id(n)), null);
			writer.Commit(null);
			writer.Close();

			IndexReader reader = IndexReader.Open(dir, true, null);
			int expected = Segments * DocsPerSegment - (Segments * DocsPerSegment + 2) / 3;
			Assert.AreEqual(expected, reader.NumDocs());
			for (int n = 0; n < Segments * DocsPerSegment; n++)
			{
				TermDocs termDocs = reader.TermDocs(new Term("id", Id(n)), null);
				Assert.AreEqual(n % 3 != 0, termDocs.Next(null), Id(n));
				termDocs.Close();
			}
			reader.Close();
			dir.Close();
		}

		[Test]
		public virtual void TestApplyingDeletesAllocatesNoTermCopies()
		{
			RAMDirectory dir = CreateIndex();
			IndexWriter writer = new IndexWriter(dir, new WhitespaceAnalyzer(), false, IndexWriter.MaxFieldLength.UNLIMITED, null);
			writer.SetMergeScheduler(new SerialMergeScheduler(), null);

			const int deletes = 2000;
			Term[] terms = new Term[deletes];
			for (int i = 0; i < deletes; i++)
				terms[i] = new Term("id", Id(i * 3));

			long before = GC.GetAllocatedBytesForCurrentThread();
			foreach (Term term in terms)
				writer.DeleteDocuments(term, null);
			writer.Commit(null);
			double perDelete = (double) (GC.GetAllocatedBytesForCurrentThread() - before) / deletes;

			writer.Close();
			dir.Close();

			// each delete is applied to every segment; what is left is buffering the delete itself
			System.Console.WriteLine("bytes allocated per delete, applied to " + Segments + " segments: " + perDelete);
			Assert.Less(perDelete, 600, "bytes allocated per delete");
		}

		private static RAMDirectory CreateIndex()
		{
			RAMDirectory dir = new RAMDirectory();
			IndexWriter writer = new IndexWriter(dir, new WhitespaceAnalyzer(), true, IndexWriter.MaxFieldLength.UNLIMITED, null);
			writer.SetMergeScheduler(new SerialMergeScheduler(), null);
			writer.SetMergePolicy(new LogDocMergePolicy(writer));
			writer.MergeFactor = 1000;
			for (int segment = 0; segment < Segments; segment++)
			{
				for (int i = 0; i < DocsPerSegment; i++)
				{
					Document doc = new Document();
					doc.Add(new Field("id", Id(segment * DocsPerSegment + i), Field.Store.NO, Field.Index.NOT_ANALYZED));
					writer.AddDocument(doc, null);
				}
				writer.Commit(null);
			}
			writer.Close();
			return dir;
		}

		private static string Id(int n)
		{
			return "doc" + n.ToString("D6");
		}
	}
}
